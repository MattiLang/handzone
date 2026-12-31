"""The only module that talks to franky/libfranka.

Kept deliberately small so that it could be replaced (direct libfranka, a
franka_ros2 bridge) without touching validation, protocol or server code.
franky runs the 1 kHz control loop and Ruckig trajectory generation in its own
real-time thread; calls here only hand over new targets.

Thread model: arm commands are serialised by the caller on one worker thread;
``read`` and ``poll`` may be called concurrently from the state thread; gripper
commands run on their own thread (libfranka gripper calls block), and
``gripper_stop`` is called from another one, so it can interrupt them.
"""

from __future__ import annotations

import logging
import os
import random
import threading
from concurrent.futures import Future
from dataclasses import dataclass
from enum import Enum

import franky
import numpy as np

from . import fr3

log = logging.getLogger(__name__)

_MIN_GRASP_WIDTH = 0.003  # [m] narrower than this counts as "closed on nothing"


# The CPU shared by the threads that run and stop gripper commands (see ``_on_gripper_cpu``).
_GRIPPER_CPU = random.choice(sorted(os.sched_getaffinity(0)))


def _on_gripper_cpu(call, *, yielding: bool):
    """Run a blocking gripper call on a thread of its own, on the CPU shared by all gripper calls.

    libfranka sends and receives gripper messages under one unfair mutex. A blocking move or grasp
    releases it only for an instant between 10 ms waits, so a concurrent stop() normally gets it
    only once the move has finished. On a shared CPU, with the move's thread ``yielding`` (idle
    priority), the waiting stop runs as soon as the mutex is released. The same CPU alone is not
    enough: a new stop thread can queue behind the move's thread for its whole duration.
    """
    result: Future = Future()

    def run() -> None:
        try:
            thread = threading.get_native_id()
            os.sched_setaffinity(thread, {_GRIPPER_CPU})
            if yielding:
                # Irreversible without privileges, hence a new thread per call.
                os.sched_setscheduler(thread, os.SCHED_IDLE, os.sched_param(0))
        except OSError as e:
            log.warning("Cannot set up the gripper thread (%s): a stop may reach the gripper "
                        "only after its current command", e)
        try:
            result.set_result(call())
        except BaseException as e:
            result.set_exception(e)

    threading.Thread(target=run, name="gripper-call", daemon=True).start()
    return result.result()


class Control(Enum):
    JOINT_POSITION = "joint_position"
    JOINT_VELOCITY = "joint_velocity"
    CARTESIAN_VELOCITY = "cartesian_velocity"


_STOP_MOTION = {
    Control.JOINT_POSITION: franky.JointStopMotion,
    Control.JOINT_VELOCITY: franky.JointVelocityStopMotion,
    Control.CARTESIAN_VELOCITY: franky.CartesianVelocityStopMotion,
}

_MODES = {
    franky.RobotMode.Idle: "idle",
    franky.RobotMode.Move: "moving",
    franky.RobotMode.Guiding: "guiding",
    franky.RobotMode.Reflex: "error",
    franky.RobotMode.UserStopped: "user_stopped",
    franky.RobotMode.AutomaticErrorRecovery: "error",
    franky.RobotMode.Other: "error",
}


@dataclass(frozen=True)
class Snapshot:
    q: np.ndarray
    dq: np.ndarray
    elbow: float
    robot_mode: str
    has_errors: bool
    errors: str | None


@dataclass(frozen=True)
class MotionStatus:
    running: bool
    error: str | None = None


@dataclass(frozen=True)
class GripperSnapshot:
    width: float
    grasped: bool


class FrankyBackend:
    def __init__(self, host: str, *, max_dynamics_factor: float, torque_threshold: float,
                 force_threshold: float, gripper: bool, realtime: bool = True):
        log.info("Connecting to robot at %s; applying collision thresholds: %.1f Nm (joints), %.1f N (Cartesian)",
                 host, torque_threshold, force_threshold)
        self.robot = franky.Robot(host, relative_dynamics_factor=max_dynamics_factor,
                                  default_torque_threshold=torque_threshold,
                                  default_force_threshold=force_threshold,
                                  realtime_config=(franky.RealtimeConfig.Enforce if realtime
                                                   else franky.RealtimeConfig.Ignore))
        # franky defaults to Panda limits, which exceed the FR3 rectangular limits.
        for limit, fr3_value in ((self.robot.joint_velocity_limit, fr3.DQ_PLAN),
                                 (self.robot.joint_acceleration_limit, fr3.DDQ_MAX),
                                 (self.robot.joint_jerk_limit, fr3.DDDQ_MAX)):
            limit.set(np.minimum(fr3_value, limit.max))
        log.info("Joint velocity limits: %s rad/s at dynamics factor %.2f",
                 self.robot.joint_velocity_limit.get(), max_dynamics_factor)
        self.gripper = franky.Gripper(host) if gripper else None
        self.gripper_max_width = self.gripper.max_width if self.gripper else None
        self._control: Control | None = None
        self._lock = threading.Lock()
        self._pending_error: str | None = None

    # --- state ---------------------------------------------------------------

    def read(self) -> Snapshot:
        s = self.robot.state
        has_errors = self.robot.has_errors
        return Snapshot(
            q=np.array(s.q), dq=np.array(s.dq),
            elbow=float(s.elbow.joint_3_pos),
            robot_mode=_MODES.get(s.robot_mode, "error"),
            # Note: bool(state.current_errors) is True even when empty; use has_errors.
            has_errors=has_errors, errors=str(s.current_errors) if has_errors else None)

    def flange_to_tcp(self) -> np.ndarray:
        return np.array(self.robot.state.F_T_EE.matrix)

    def poll(self) -> MotionStatus:
        running = not self._idle()
        error, self._pending_error = self._pending_error, None
        return MotionStatus(running=running, error=error)

    def _idle(self) -> bool:
        """True if no motion runs. franky raises a failed motion's exception only once
        (from poll/join), so keep it for the next ``poll`` instead of losing it."""
        try:
            return bool(self.robot.poll_motion())
        except franky.Exception as e:
            if "preempted" not in str(e):
                self._pending_error = str(e)
            return True

    # --- arm ---------------------------------------------------------------

    def move_joints(self, waypoints: list[np.ndarray], speed: float) -> None:
        factor = franky.RelativeDynamicsFactor(speed)
        if len(waypoints) == 1:
            motion = franky.JointMotion(franky.JointState(list(waypoints[0])), relative_dynamics_factor=factor)
        else:
            motion = franky.JointWaypointMotion(
                [franky.JointWaypoint(franky.JointState(list(q))) for q in waypoints],
                relative_dynamics_factor=factor)
        self._start(Control.JOINT_POSITION, motion)

    def jog_joints(self, dq: np.ndarray, ttl_ms: int) -> None:
        self._start(Control.JOINT_VELOCITY, franky.JointVelocityMotion(list(dq), duration=franky.Duration(ttl_ms)))

    def jog_cartesian(self, twist: np.ndarray, ttl_ms: int) -> None:
        velocity = franky.RobotVelocity(franky.Twist(twist[:3], twist[3:]))
        self._start(Control.CARTESIAN_VELOCITY,
                    franky.CartesianVelocityMotion(velocity, duration=franky.Duration(ttl_ms)))

    def stop(self) -> None:
        """Controlled, jerk-limited stop of whatever is running. Blocks until at rest."""
        with self._lock:
            if self._control is not None and not self._idle():
                self.robot.move(_STOP_MOTION[self._control](), asynchronous=True)
                self._join()

    def recover(self) -> bool:
        with self._lock:
            ok = bool(self.robot.recover_from_errors())
            self._control = None
            return ok

    def _start(self, control: Control, motion) -> None:
        with self._lock:
            running = not self._idle()
            if running and self._control is not control:
                # franky cannot change the control signal type mid-motion:
                # bring the current motion to rest first.
                self.robot.move(_STOP_MOTION[self._control](), asynchronous=True)
                self._join()
            self._control = control
            self.robot.move(motion, asynchronous=True)  # preempts a running motion of the same type

    def _join(self) -> None:
        try:
            self.robot.join_motion()
        except franky.Exception as e:
            if "preempted" not in str(e):
                self._pending_error = str(e)

    # --- gripper -------------------------------------------------------------

    def gripper_state(self) -> GripperSnapshot | None:
        if self.gripper is None:
            return None
        s = self.gripper.state
        return GripperSnapshot(width=float(s.width), grasped=bool(s.is_grasped))

    def gripper_command(self, action: str, width: float | None, speed: float, force: float | None) -> bool:
        return _on_gripper_cpu(lambda: self._gripper_command(action, width, speed, force), yielding=True)

    def _gripper_command(self, action: str, width: float | None, speed: float, force: float | None) -> bool:
        g = self.gripper
        if action == "home":
            return bool(g.homing())
        if action == "open":
            return bool(g.open(speed))
        if action == "move":
            return bool(g.move(width, speed))
        if width is None:
            # Unknown object: libfranka would report success even when closing on
            # nothing (width ~0), so additionally require a minimum held width.
            ok = g.grasp(0.0, speed, force, epsilon_inner=0.0, epsilon_outer=g.max_width)
            return bool(ok) and g.width > _MIN_GRASP_WIDTH
        return bool(g.grasp(width, speed, force, epsilon_inner=0.01, epsilon_outer=0.01))

    def gripper_stop(self) -> None:
        """Interrupt a running gripper command; call from another thread (see ``_on_gripper_cpu``)."""
        if self.gripper is not None:
            _on_gripper_cpu(self.gripper.stop, yielding=False)
