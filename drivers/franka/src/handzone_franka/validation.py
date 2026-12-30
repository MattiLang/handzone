"""Command validation and runtime monitoring.

This is the only place where joint and workspace limits are enforced in
software (franky-sim enforces none; the real robot only reacts with reflexes).
It is a plausibility layer, NOT a safety function: Franka's safety functions,
the enabling device and the emergency stop remain the protective measures.

Every constraint is a signed margin (>= 0 means satisfied). A configuration
"violates" a constraint when its margin is negative AND worse than where the
motion started, so a robot that starts outside the envelope (e.g. after
hand-guiding) can always be moved back in, but never further out.
"""

from __future__ import annotations

from dataclasses import dataclass

import numpy as np

from . import fr3
from .config import Config

_EPS = 1e-6
# Motions are planned this far inside the operating range, which the runtime monitor
# enforces: a goal on the edge would trip the monitor when the arm settles past it.
PLAN_SLACK = 0.01  # rad
# A joints or pose move may start this far outside the operating range (its goal is
# inside, so every joint moves back in): recovers a robot that settled just past the edge.
RECOVERY_TOLERANCE = 0.02  # rad

# Franka Hand in the hand frame (origin at the flange, axes as the TCP frame), from franka_description
# franka_hand.xacro, each enlarged by about 5 mm. The fingers are taken fully open (40 mm each): the
# worst case whatever the gripper does during a motion. The fingertips end 9.5 mm below the TCP.
_HAND_HOUSING = (np.array([0.0, -0.055, 0.04]), np.array([0.0, 0.055, 0.04]), 0.045)  # capsule: ends, radius
_FINGER_POINTS = np.array([[x, s * y, z]
                           for x in (-0.012, 0.012)
                           for s in (-1.0, 1.0)
                           for y in (0.0, 0.067)
                           for z in (0.0584, 0.115)])
# A jog's predicted motion is checked at these fractions of its horizon, not only at its end.
_JOG_SAMPLES = (0.25, 0.5, 0.75, 1.0)


class Rejected(Exception):
    def __init__(self, code: str, message: str):
        super().__init__(message)
        self.code = code
        self.message = message


@dataclass(frozen=True)
class Plan:
    """A validated arm motion."""

    kind: str  # "joints" | "joint_path" | "linear" | "pose_path"
    waypoints: list[np.ndarray]  # joint goals; for "linear" the IK-sampled path
    line: tuple[np.ndarray, np.ndarray] | None = None  # TCP start and end of a "linear" move
    keys: list[int] | None = None  # for "pose_path": index in waypoints where each pose is reached

    @property
    def q_goal(self) -> np.ndarray:
        return self.waypoints[-1]


class Validator:
    def __init__(self, config: Config):
        self.cfg = config
        # Operating range: enforced at runtime. Planning range: where goals and jogs may go.
        self.q_min = config.q_min
        self.q_max = config.q_max
        self.plan_q_min = self.q_min + PLAN_SLACK
        self.plan_q_max = self.q_max - PLAN_SLACK
        self.tcp = config.end_effector.matrix()
        ws = config.workspace
        self._box_min = np.array(ws.box_min)
        self._box_max = np.array(ws.box_max)
        self._z_floor = ws.table_height + np.array(
            [ws.link_clearance] * 5 + [ws.flange_clearance, ws.tcp_clearance])
        self._hand = config.end_effector.franka_hand
        self._hand_floor = ws.table_height + ws.hand_clearance
        self._hand_rotation = self.tcp[:3, :3]
        self.factor = config.policy.max_dynamics_factor

    # --- margins ------------------------------------------------------------

    def joint_margins(self, q: np.ndarray) -> np.ndarray:
        return np.concatenate([q - self.q_min, self.q_max - q])

    def workspace_margins(self, q: np.ndarray) -> np.ndarray:
        frames = fr3.forward_frames(q, self.tcp)
        # Frames 3..7, flange, TCP must stay above the table.
        z = frames[2:, 2, 3]
        tcp = frames[-1][:3, 3]
        return np.concatenate([z - self._z_floor, self._hand_margins(frames[fr3.DOF]),
                               tcp - self._box_min, self._box_max - tcp])

    def _hand_margins(self, flange: np.ndarray) -> np.ndarray:
        """Lowest point of the hand housing and of the fingers above the table clearance."""
        if not self._hand:
            return np.full(2, np.inf)
        rotation = flange[:3, :3] @ self._hand_rotation
        origin = flange[:3, 3]
        start, end, radius = _HAND_HOUSING
        housing = min((rotation @ start)[2], (rotation @ end)[2]) + origin[2] - radius
        fingers = float(np.min(_FINGER_POINTS @ rotation.T[:, 2])) + origin[2]
        return np.array([housing, fingers]) - self._hand_floor

    def lowest_hand_z(self, q: np.ndarray) -> float | None:
        """Base-frame z of the lowest point of the hand model, or None without a Franka Hand."""
        if not self._hand:
            return None
        return float(np.min(self._hand_margins(fr3.forward_frames(q, self.tcp)[fr3.DOF]))) + self._hand_floor

    def _workspace_violation(self, q: np.ndarray, reference: np.ndarray) -> str | None:
        m, m_ref = self.workspace_margins(q), self.workspace_margins(reference)
        bad = (m < 0) & (m < m_ref - _EPS)
        if not bad.any():
            return None
        i = int(np.argmax(bad))
        names = [f"frame {k} above table" for k in range(3, 8)] + ["flange above table", "TCP above table"] \
            + ["gripper housing above table", "fingertips above table"] \
            + [f"TCP {a} >= box min" for a in "xyz"] + [f"TCP {a} <= box max" for a in "xyz"]
        return f"{names[i]} violated by {-m[i] * 1000:.0f} mm"

    @staticmethod
    def _joint_violation_text(q: np.ndarray, q_min: np.ndarray, q_max: np.ndarray) -> str | None:
        parts = []
        for i in range(fr3.DOF):
            if q[i] < q_min[i]:
                parts.append(f"joint {i + 1} below range by {np.degrees(q_min[i] - q[i]):.1f} deg")
            elif q[i] > q_max[i]:
                parts.append(f"joint {i + 1} above range by {np.degrees(q[i] - q_max[i]):.1f} deg")
        return "; ".join(parts) or None

    # --- planned motions ----------------------------------------------------

    def check_start(self, q: np.ndarray, recovery: bool = False) -> None:
        """Rejects a start outside the operating range.

        With ``recovery`` (the caller then checks the goal inside the planning range)
        up to RECOVERY_TOLERANCE outside is accepted.
        """
        tolerance = RECOVERY_TOLERANCE if recovery else 0.0
        text = self._joint_violation_text(q, self.q_min - tolerance, self.q_max + tolerance)
        if text:
            raise Rejected("start_outside_joint_limits",
                           f"Robot is outside its operating range ({text}). "
                           "Jog it back or reposition it in guiding mode.")

    def check_joint_goal(self, q: np.ndarray) -> None:
        text = self._joint_violation_text(q, self.plan_q_min, self.plan_q_max)
        if text:
            raise Rejected("joint_limits", f"Target outside the operating range: {text}.")

    def check_segment(self, q_from: np.ndarray, q_to: np.ndarray, start: np.ndarray) -> None:
        """Workspace check along the straight joint-space segment (sampled every 0.05 rad).

        Ruckig's time-synchronised joint motion is close to, but not exactly, this
        line; the runtime monitor covers the remainder.
        """
        steps = max(2, int(np.ceil(np.max(np.abs(q_to - q_from)) / 0.05)) + 1)
        for s in np.linspace(0.0, 1.0, steps):
            violation = self._workspace_violation(q_from + s * (q_to - q_from), start)
            if violation:
                raise Rejected("workspace", f"Motion leaves the allowed workspace: {violation}.")

    def plan_joints(self, start: np.ndarray, goals: list[np.ndarray], kind: str) -> Plan:
        self.check_start(start, recovery=True)
        previous = start
        for goal in goals:
            self.check_joint_goal(goal)
            self.check_segment(previous, goal, start)
            previous = goal
        return Plan(kind, [np.asarray(g, float) for g in goals])

    def check_target_position(self, position: np.ndarray) -> None:
        """Rejects a TCP target below the table clearance or outside the allowed box."""
        below = self._z_floor[-1] - position[2]
        if below > 0:
            raise Rejected("workspace", f"Target is {below * 1000:.0f} mm below the table clearance.")
        for axis, value, low, high in zip("xyz", position, self._box_min, self._box_max, strict=True):
            if value < low or value > high:
                side, by = ("below", low - value) if value < low else ("above", value - high)
                raise Rejected("workspace", f"Target is outside the allowed workspace ({axis} {side} it by "
                                            f"{by * 1000:.0f} mm).")

    def solve_pose(self, pose: np.ndarray, seed: np.ndarray, elbow: float | None) -> np.ndarray:
        self.check_target_position(pose[:3, 3])
        result = fr3.inverse(pose, seed, self.plan_q_min, self.plan_q_max, elbow=elbow, tcp=self.tcp)
        if result.q is None:
            raise Rejected("unreachable",
                           f"No joint configuration reaches this pose within the operating range "
                           f"(closest: {result.position_error * 1000:.1f} mm).")
        return result.q

    def plan_linear(self, start: np.ndarray, pose: np.ndarray) -> Plan:
        """Straight TCP line at constant elbow, IK-sampled every 1 cm / 2 deg.

        The line is executed as this joint path, not as a Cartesian command: the
        robot then runs exactly the configurations checked here, and the
        controller's own redundancy resolution (which the simulator does not
        model) cannot swing the arm away from the line.
        """
        self.check_start(start)
        path, line = self._linear_segment(start, pose, start)
        return Plan("linear", path, line=line)

    def _linear_segment(self, q_from: np.ndarray, pose: np.ndarray, start: np.ndarray):
        """IK-sampled straight TCP line from ``q_from`` to ``pose`` at q_from's elbow."""
        self.check_target_position(pose[:3, 3])
        frames = fr3.forward_frames(q_from, self.tcp)
        p0, r0 = frames[-1][:3, 3], frames[-1][:3, :3]
        rot = fr3.rotation_error(pose[:3, :3], r0)
        steps = max(2, int(np.ceil(max(np.linalg.norm(pose[:3, 3] - p0) / 0.01,
                                       np.linalg.norm(rot) / np.radians(2)))) + 1)
        elbow = float(q_from[2])
        path, q = [], q_from
        for s in np.linspace(0.0, 1.0, steps)[1:]:
            target = np.eye(4)
            target[:3, :3] = _axis_angle(rot * s) @ r0
            target[:3, 3] = p0 + s * (pose[:3, 3] - p0)
            q = self.solve_pose(target, q, elbow)
            violation = self._workspace_violation(q, start)
            if violation:
                raise Rejected("workspace", f"Line leaves the allowed workspace: {violation}.")
            path.append(q)
        return path, (p0.copy(), pose[:3, 3].copy())

    def plan_pose_path(self, start: np.ndarray, poses: list[tuple[np.ndarray, float | None, bool]]) -> Plan:
        """Poses reached in order, each solved from the previous one (not from ``start``).

        Each entry is (pose, elbow, linear): a linear pose is reached along a straight
        TCP line at the previous pose's elbow, any other by a joint motion whose IK is
        seeded with the previous configuration. Every segment is checked like the
        corresponding single move.
        """
        self.check_start(start, recovery=not poses[0][2])
        path: list[np.ndarray] = []
        keys: list[int] = []
        q = start
        for i, (pose, elbow, linear) in enumerate(poses, start=1):
            try:
                if linear:
                    if self._joint_violation_text(q, self.q_min, self.q_max):
                        raise Rejected("start_outside_joint_limits",
                                       "A straight line cannot start outside the operating range.")
                    segment, _ = self._linear_segment(q, pose, start)
                else:
                    goal = self.solve_pose(pose, q, elbow)
                    self.check_joint_goal(goal)
                    self.check_segment(q, goal, start)
                    segment = [goal]
            except Rejected as e:
                raise Rejected(e.code, f"Pose {i}: {e.message}") from None
            path.extend(segment)
            keys.append(len(path) - 1)
            q = path[-1]
        return Plan("pose_path", path, keys=keys)

    def line_deviation(self, q: np.ndarray, line: tuple[np.ndarray, np.ndarray]) -> float:
        """Distance [m] of the TCP at ``q`` from the segment ``line``."""
        p = fr3.forward(q, self.tcp)[:3, 3]
        a, b = line
        d = b - a
        s = float(np.clip(np.dot(p - a, d) / np.dot(d, d), 0.0, 1.0)) if np.dot(d, d) > 0 else 0.0
        return float(np.linalg.norm(p - (a + s * d)))

    # --- jogging --------------------------------------------------------------

    def limit_joint_jog(self, q: np.ndarray, dq: np.ndarray, horizon: float) -> np.ndarray:
        """Clamp a joint velocity command and zero joints that would leave the range.

        A joint is allowed to move if, after the command horizon plus braking
        distance, it is inside the range, or if it is moving back towards it.
        """
        dq = np.clip(dq, -fr3.DQ_PLAN * self.factor, fr3.DQ_PLAN * self.factor)
        q_pred = q + dq * horizon + np.sign(dq) * self._braking_distance(dq)
        lo, hi = self.plan_q_min, self.plan_q_max
        outward = ((q_pred < lo) & (dq < 0)) | ((q_pred > hi) & (dq > 0))
        inward_from_outside = ((q < lo) & (dq > 0)) | ((q > hi) & (dq < 0))
        dq = np.where(outward & ~inward_from_outside, 0.0, dq)
        travel = dq * horizon + np.sign(dq) * self._braking_distance(dq)
        for fraction in _JOG_SAMPLES:
            violation = self._workspace_violation(q + fraction * travel, q)
            if violation:
                raise Rejected("workspace", f"Jog would leave the allowed workspace: {violation}.")
        return dq

    def joint_velocity_for_twist(self, q: np.ndarray, twist: np.ndarray) -> np.ndarray:
        jac = fr3.jacobian(fr3.forward_frames(q, self.tcp))
        return np.linalg.pinv(jac, rcond=1e-3) @ twist

    def limit_cartesian_jog(self, q: np.ndarray, twist: np.ndarray, horizon: float) -> np.ndarray:
        policy = self.cfg.policy
        twist = twist.copy()
        lin, ang = np.linalg.norm(twist[:3]), np.linalg.norm(twist[3:])
        if lin > policy.max_jog_linear_speed:
            twist[:3] *= policy.max_jog_linear_speed / lin
        if ang > policy.max_jog_angular_speed:
            twist[3:] *= policy.max_jog_angular_speed / ang
        dq = self.joint_velocity_for_twist(q, twist)
        # Scale the whole twist (keeping its direction) if a joint would exceed its velocity cap.
        caps = fr3.DQ_PLAN * self.factor
        scale = min(1.0, float(np.min(caps / np.maximum(np.abs(dq), 1e-12))))
        twist, dq = twist * scale, dq * scale
        limited = self.limit_joint_jog(q, dq, horizon)
        if not np.allclose(limited, dq, atol=1e-9):
            raise Rejected("joint_limits", "Jog would move a joint out of its operating range.")
        return twist

    def _braking_distance(self, dq: np.ndarray) -> np.ndarray:
        # v^2 / 2a with a 50 % allowance for jerk-limited ramps and state latency.
        return 1.5 * dq**2 / (2.0 * fr3.DDQ_MAX * self.factor)

    # --- runtime ----------------------------------------------------------------

    def monitor(self, q: np.ndarray, dq: np.ndarray, lookahead: float = 0.1) -> str | None:
        """Violation that is getting worse within ``lookahead`` seconds, or None."""
        q_next = q + dq * lookahead
        m_now, m_next = self.joint_margins(q), self.joint_margins(q_next)
        bad = (m_next < 0) & (m_next < m_now - _EPS)
        if bad.any():
            joint = int(np.argmax(bad)) % fr3.DOF + 1
            return f"joint {joint} is moving out of its operating range"
        return self._workspace_violation(q_next, q)


def _axis_angle(rotvec: np.ndarray) -> np.ndarray:
    angle = np.linalg.norm(rotvec)
    if angle < 1e-12:
        return np.eye(3)
    k = rotvec / angle
    kx = np.array([[0, -k[2], k[1]], [k[2], 0, -k[0]], [-k[1], k[0], 0]])
    return np.eye(3) + np.sin(angle) * kx + (1 - np.cos(angle)) * kx @ kx
