"""Franka Research 3 model: limits and kinematics.

All values are in SI units (m, rad) and expressed in the robot base frame
``fr3_link0`` (x forward, y left, z up), as used by libfranka.

Sources:
  * Joint limits and kinematic parameters: Franka robot specifications,
    https://frankarobotics.github.io/docs/robot_specifications.html
  * Franka Hand flange-to-TCP transform (F_T_EE): libfranka default
    end-effector configuration, confirmed in franky-sim and against
    poses recorded on the physical robot (tests/fixtures/recorded_poses.json).
"""

from __future__ import annotations

from dataclasses import dataclass

import numpy as np

DOF = 7

# "Suggested rectangular position-velocity limits". Inside this position box
# the constant velocity caps below are valid; the FR3's true velocity limit is
# position- and direction-dependent, so motion generators with constant limits
# (Ruckig, i.e. franky) must stay inside this box.
Q_MIN = np.array([-2.3476, -1.5454, -2.4937, -2.7714, -2.5100, 0.7773, -2.7045])
Q_MAX = np.array([2.3476, 1.5454, 2.4937, -0.4226, 2.5100, 4.2841, 2.7045])
DQ_MAX = np.array([2.0, 1.0, 1.5, 1.25, 3.0, 1.5, 3.0])

# Motions are planned below DQ_MAX x factor, which is the cap the driver states: executed
# speed can exceed the plan by a few % (3 % measured on the robot, up to ~10 % in franky-sim).
SPEED_MARGIN = 0.9
DQ_PLAN = DQ_MAX * SPEED_MARGIN

# Full mechanical range, for diagnostics only (never used for planning).
Q_MIN_FULL = np.array([-2.9007, -1.8361, -2.9007, -3.0770, -2.8763, 0.4398, -3.0508])
Q_MAX_FULL = np.array([2.9007, 1.8361, 2.9007, -0.1169, 2.8763, 4.6216, 3.0508])

# Nominal maxima. Operational values are a fraction set by session policy.
DDQ_MAX = np.full(DOF, 10.0)
DDDQ_MAX = np.full(DOF, 5000.0)

GRIPPER_MAX_WIDTH = 0.08

# Modified (Craig) Denavit-Hartenberg parameters: (a, d, alpha) per joint,
# followed by the fixed flange transform. Frame i = Rx(alpha) Tx(a) Rz(q_i) Tz(d).
_DH = np.array([
    [0.0, 0.333, 0.0],
    [0.0, 0.0, -np.pi / 2],
    [0.0, 0.316, np.pi / 2],
    [0.0825, 0.0, np.pi / 2],
    [-0.0825, 0.384, -np.pi / 2],
    [0.0, 0.0, np.pi / 2],
    [0.088, 0.0, np.pi / 2],
])
_FLANGE_D = 0.107


def _rot_z(theta: float) -> np.ndarray:
    c, s = np.cos(theta), np.sin(theta)
    return np.array([[c, -s, 0, 0], [s, c, 0, 0], [0, 0, 1, 0], [0, 0, 0, 1.0]])


def _translation(x: float, y: float, z: float) -> np.ndarray:
    t = np.eye(4)
    t[:3, 3] = (x, y, z)
    return t


def _dh(a: float, d: float, alpha: float, theta: float) -> np.ndarray:
    ca, sa = np.cos(alpha), np.sin(alpha)
    ct, st = np.cos(theta), np.sin(theta)
    return np.array([
        [ct, -st, 0.0, a],
        [st * ca, ct * ca, -sa, -d * sa],
        [st * sa, ct * sa, ca, d * ca],
        [0.0, 0.0, 0.0, 1.0],
    ])


HAND_TCP = _translation(0.0, 0.0, 0.1034) @ _rot_z(-np.pi / 4)
"""Default Franka Hand flange-to-TCP transform (F_T_EE)."""


def forward_frames(q: np.ndarray, tcp: np.ndarray = HAND_TCP) -> np.ndarray:
    """Return the base-frame poses of joint frames 1..7, the flange and the TCP.

    Shape (9, 4, 4). Frame i (index i-1) rotates about its own z axis by q_i.
    """
    q = np.asarray(q, dtype=float)
    frames = np.empty((DOF + 2, 4, 4))
    t = np.eye(4)
    for i in range(DOF):
        a, d, alpha = _DH[i]
        t = t @ _dh(a, d, alpha, q[i])
        frames[i] = t
    frames[DOF] = t @ _translation(0.0, 0.0, _FLANGE_D)
    frames[DOF + 1] = frames[DOF] @ tcp
    return frames


def forward(q: np.ndarray, tcp: np.ndarray = HAND_TCP) -> np.ndarray:
    """TCP pose (4x4) in the base frame."""
    return forward_frames(q, tcp)[-1]


def jacobian(frames: np.ndarray) -> np.ndarray:
    """Geometric TCP Jacobian (6x7, linear rows first) from ``forward_frames``."""
    p_tcp = frames[-1][:3, 3]
    jac = np.empty((6, DOF))
    for i in range(DOF):
        z = frames[i][:3, 2]
        jac[:3, i] = np.cross(z, p_tcp - frames[i][:3, 3])
        jac[3:, i] = z
    return jac


def rotation_error(r_target: np.ndarray, r_current: np.ndarray) -> np.ndarray:
    """Rotation vector (axis * angle, base frame) taking r_current to r_target."""
    r = r_target @ r_current.T
    quat = matrix_to_quaternion(r)  # x, y, z, w
    v, w = quat[:3], quat[3]
    if w < 0:
        v, w = -v, -w
    norm = np.linalg.norm(v)
    if norm < 1e-12:
        return 2.0 * v
    return 2.0 * np.arctan2(norm, w) * v / norm


def matrix_to_quaternion(r: np.ndarray) -> np.ndarray:
    """Rotation matrix to unit quaternion (x, y, z, w)."""
    m = r[:3, :3]
    tr = np.trace(m)
    if tr > 0:
        s = 2.0 * np.sqrt(tr + 1.0)
        q = [(m[2, 1] - m[1, 2]) / s, (m[0, 2] - m[2, 0]) / s, (m[1, 0] - m[0, 1]) / s, 0.25 * s]
    elif m[0, 0] > m[1, 1] and m[0, 0] > m[2, 2]:
        s = 2.0 * np.sqrt(1.0 + m[0, 0] - m[1, 1] - m[2, 2])
        q = [0.25 * s, (m[0, 1] + m[1, 0]) / s, (m[0, 2] + m[2, 0]) / s, (m[2, 1] - m[1, 2]) / s]
    elif m[1, 1] > m[2, 2]:
        s = 2.0 * np.sqrt(1.0 + m[1, 1] - m[0, 0] - m[2, 2])
        q = [(m[0, 1] + m[1, 0]) / s, 0.25 * s, (m[1, 2] + m[2, 1]) / s, (m[0, 2] - m[2, 0]) / s]
    else:
        s = 2.0 * np.sqrt(1.0 + m[2, 2] - m[0, 0] - m[1, 1])
        q = [(m[0, 2] + m[2, 0]) / s, (m[1, 2] + m[2, 1]) / s, 0.25 * s, (m[1, 0] - m[0, 1]) / s]
    q = np.array(q)
    return q / np.linalg.norm(q)


def quaternion_to_matrix(quat: np.ndarray) -> np.ndarray:
    """Unit quaternion (x, y, z, w) to 3x3 rotation matrix."""
    x, y, z, w = np.asarray(quat, dtype=float) / np.linalg.norm(quat)
    return np.array([
        [1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w)],
        [2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w)],
        [2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y)],
    ])


def pose_matrix(position, quaternion) -> np.ndarray:
    t = np.eye(4)
    t[:3, :3] = quaternion_to_matrix(quaternion)
    t[:3, 3] = position
    return t


@dataclass(frozen=True)
class IKResult:
    q: np.ndarray | None
    position_error: float
    rotation_error: float


def inverse(
    target: np.ndarray,
    seed: np.ndarray,
    q_min: np.ndarray = Q_MIN,
    q_max: np.ndarray = Q_MAX,
    elbow: float | None = None,
    tcp: np.ndarray = HAND_TCP,
    position_tolerance: float = 1e-5,
    rotation_tolerance: float = 1e-4,
    max_iterations: int = 150,
) -> IKResult:
    """Numerical IK for a TCP pose, resolving redundancy deterministically.

    Damped least squares with joint-limit clamping. Redundancy is resolved by
    staying close to ``seed`` (null-space attraction), or by fixing joint 3
    when ``elbow`` is given (libfranka's elbow parameter is the joint-3
    position). Several deterministic restarts are tried, seed first, so the
    returned solution is the one nearest the current configuration whenever
    that converges.
    """
    seed = np.clip(np.asarray(seed, dtype=float), q_min, q_max)
    if elbow is not None:
        seed = seed.copy()
        seed[2] = elbow
    centre = 0.5 * (q_min + q_max)
    starts = [seed] + [seed + f * (centre - seed) for f in (0.25, 0.5, 1.0)]
    best = IKResult(None, np.inf, np.inf)
    for start in starts:
        result = _solve(target, start, seed, q_min, q_max, elbow, tcp,
                        position_tolerance, rotation_tolerance, max_iterations)
        if result.q is not None:
            return result
        if result.position_error < best.position_error:
            best = result
    return best


def _solve(target, start, rest, q_min, q_max, elbow, tcp, pos_tol, rot_tol, max_iterations):
    q = start.copy()
    active = np.ones(DOF, dtype=bool)
    if elbow is not None:
        active[2] = False
    damping = 1e-2
    pos_err = rot_err = np.inf
    for _ in range(max_iterations):
        frames = forward_frames(q, tcp)
        error = np.concatenate([target[:3, 3] - frames[-1][:3, 3],
                                rotation_error(target[:3, :3], frames[-1][:3, :3])])
        pos_err, rot_err = np.linalg.norm(error[:3]), np.linalg.norm(error[3:])
        if pos_err < pos_tol and rot_err < rot_tol:
            return IKResult(q, pos_err, rot_err)
        # Null-space attraction only while far from the target: with a damped
        # pseudo-inverse it is not exactly null and would stall convergence.
        near = pos_err < 1e-3 and rot_err < 1e-2
        jac = jacobian(frames)[:, active]
        lam = damping * (0.1 if near else 1.0)
        jac_pinv = jac.T @ np.linalg.inv(jac @ jac.T + lam**2 * np.eye(6))
        step = np.zeros(DOF)
        step[active] = jac_pinv @ error
        if elbow is None and not near:
            null = np.eye(DOF) - jac_pinv @ jac
            step += null @ (0.1 * (rest - q))
        largest = np.max(np.abs(step))
        if largest > 0.2:
            step *= 0.2 / largest
        q = np.clip(q + step, q_min, q_max)
    return IKResult(None, pos_err, rot_err)
