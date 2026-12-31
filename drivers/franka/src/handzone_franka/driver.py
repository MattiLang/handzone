"""Command lifecycle, epochs, deadman jogging, runtime monitoring.

The driver is transport-agnostic: the server attaches one client by giving it
an async ``send`` callable and forwards raw JSON messages to ``handle``.

Concurrency: everything here runs on one asyncio loop. Blocking work runs on
executors: ``_arm`` (one thread, serialises robot commands), ``_io`` (robot
state reads), ``_grip`` (gripper commands, which block for seconds, and gripper
state reads, which on hardware block until the gripper's next state packet),
``_grip_stop`` (gripper stops, which must overtake a running gripper command), and
the loop's default executor for planning. The state loop never waits for the
gripper or for the arm to come to rest, so the state stream and the runtime
monitor keep their rate. Because planning happens off-loop, a ``stop`` can arrive
while a command is being planned; the epoch is re-checked right before
dispatch so a stopped command can never start afterwards.
"""

from __future__ import annotations

import asyncio
import json
import logging
import time
from collections import deque
from collections.abc import Awaitable, Callable
from concurrent.futures import ThreadPoolExecutor
from dataclasses import dataclass, field

import numpy as np
from pydantic import ValidationError

from . import fr3
from .backend import FrankyBackend, Snapshot
from .config import Config
from .protocol import (
    Description,
    Gripper,
    Jog,
    JointLimits,
    JointPathTarget,
    JointsTarget,
    LinearTarget,
    Move,
    PosePathTarget,
    PoseTarget,
    Preview,
    Recover,
    Result,
    State,
    Stop,
    request_adapter,
)
from .validation import Plan, Rejected, Validator

log = logging.getLogger(__name__)

JOINT_NAMES = [f"fr3_joint{i}" for i in range(1, 8)]
_PREVIEW_MAX_WAYPOINTS = 50


@dataclass
class _Active:
    id: str
    kind: str  # "move" | "jog"
    jog_mode: str | None = None
    goal: np.ndarray | None = None
    line: tuple[np.ndarray, np.ndarray] | None = None  # TCP segment of a linear move
    dispatched: bool = False
    started: float = field(default_factory=time.monotonic)
    # (code, message) once a stop was issued: the command ends "aborted" with these
    # when the arm is at rest; until then the state loop neither monitors nor finishes it.
    stopping: tuple[str, str | None] | None = None


_STOP_MESSAGES = {
    "stopped": "Stopped on request.",
    "client_disconnected": "Stopped because the controlling client disconnected.",
}
_GRIPPER_STATE_PERIOD_S = 0.2
_GRIPPER_STOP_RETRY_S = 0.05
_GRIPPER_STOP_TIMEOUT_S = 2.0  # a gripper command still running this long after a stop is reported
_LATE_TICK_FACTOR = 3.0      # warn when ticks are this many periods apart
_LATE_LOG_INTERVAL_S = 5.0
_ROBOT_LOST_S = 1.0          # robot state unreadable this long: the connection is lost, the driver exits


class RobotConnectionLost(RuntimeError):
    """The robot's state could not be read for _ROBOT_LOST_S (e.g. FCI ended or the controller restarted)."""


class Driver:
    def __init__(self, config: Config, backend: FrankyBackend):
        self.cfg = config
        self.backend = backend
        self.validator = Validator(config)
        self.epoch = 0
        self._send: Callable[[str], Awaitable[None]] | None = None
        # Messages for the client as (is a state, JSON), sent by their own task: a client that stops
        # reading must never hold up the state loop, which is also the runtime monitor.
        self._outbox: deque[tuple[bool, str]] = deque()
        self._outbox_filled = asyncio.Event()
        self._sender: asyncio.Task | None = None
        self._arm_pool = ThreadPoolExecutor(1, thread_name_prefix="arm")
        self._io_pool = ThreadPoolExecutor(1, thread_name_prefix="state")
        self._grip_pool = ThreadPoolExecutor(1, thread_name_prefix="gripper")
        self._grip_stop_pool = ThreadPoolExecutor(1, thread_name_prefix="gripper-stop")
        self._active: _Active | None = None
        # Ids of jogs that have ended (or were rejected): their late refreshes are dropped, never restarted.
        self._ended_jogs: deque[str] = deque(maxlen=256)
        self._gripper_command: str | None = None
        self._gripper_stopped = False
        self._snapshot: Snapshot | None = None
        self._gripper_state = None
        self._in_error = False
        self._seq = 0
        self._tasks: set[asyncio.Task] = set()
        self.max_tick_gap = 0.0  # [s] largest interval between state ticks, for diagnostics

    # --- client attachment -----------------------------------------------------

    @property
    def has_client(self) -> bool:
        return self._send is not None

    async def attach(self, send: Callable[[str], Awaitable[None]]) -> None:
        self._send = send
        self._outbox.clear()
        self._sender = asyncio.create_task(self._send_loop(send))
        self.epoch += 1
        log.info("Client attached (epoch %d)", self.epoch)
        await self._emit(self.description())

    async def detach(self) -> None:
        self._send = None
        if self._sender is not None:
            self._sender.cancel()
            self._sender = None
        log.info("Client detached: stopping any motion")
        await self._stop(code="client_disconnected")

    def description(self) -> Description:
        caps = ["move.joints", "move.joint_path", "move.pose", "move.linear", "move.pose_path", "preview",
                "jog.joint", "jog.cartesian", "elbow", "recover"]
        if self.backend.gripper is not None:
            caps.append("gripper")
        return Description(
            session_kind=self.cfg.robot.kind, rehearsal=self.cfg.robot.rehearsal, joint_names=JOINT_NAMES,
            limits=JointLimits(q_min=list(self.validator.plan_q_min), q_max=list(self.validator.plan_q_max),
                               dq_max=list(fr3.DQ_MAX)),
            max_dynamics_factor=self.cfg.policy.max_dynamics_factor,
            gripper_max_width=self.backend.gripper_max_width, capabilities=caps, epoch=self.epoch)

    # --- requests -----------------------------------------------------------------

    async def handle(self, raw: str | bytes) -> None:
        try:
            request = request_adapter.validate_json(raw)
        except ValidationError as e:
            first = e.errors()[0]
            where = ".".join(str(p) for p in first["loc"])
            await self._result(_raw_id(raw), "rejected", "invalid_request", f"{where}: {first['msg']}")
            return
        try:
            match request:
                case Stop():
                    log.info("Stop %s requested | %s", request.id, self._pose_text())
                    await self._stop(code="stopped")
                    await self._result(request.id, "succeeded")
                case Preview():
                    await self._preview(request)
                case Move():
                    await self._move(request)
                case Jog():
                    await self._jog(request)
                case Gripper():
                    await self._gripper(request)
                case Recover():
                    await self._recover(request)
        except Rejected as r:
            if isinstance(request, Jog):
                self._ended_jogs.append(request.id)
            if not isinstance(request, Preview):
                log.info("%s %s rejected: %s: %s | %s", type(request).__name__, request.id, r.code, r.message,
                         self._pose_text())
            await self._result(request.id, "rejected", r.code, r.message)

    def _check_epoch(self, epoch: int) -> None:
        if epoch != self.epoch:
            raise Rejected("stale_epoch", f"Command from epoch {epoch}; current epoch is {self.epoch}.")

    async def _fresh_state(self) -> Snapshot:
        snap = await self._run(self._io_pool, self.backend.read)
        if snap.has_errors:
            raise Rejected("robot_error", f"Robot is in an error state ({snap.errors}); recover first.")
        return snap

    def _plan(self, q: np.ndarray, target) -> Plan:
        v = self.validator
        match target:
            case JointsTarget():
                return v.plan_joints(q, [np.array(target.q)], "joints")
            case JointPathTarget():
                return v.plan_joints(q, [np.array(w) for w in target.waypoints], "joint_path")
            case PoseTarget():
                v.check_start(q, recovery=True)  # plan_joints checks the goal
                pose = fr3.pose_matrix(target.position, target.orientation)
                goal = v.solve_pose(pose, q, target.elbow)
                return v.plan_joints(q, [goal], "joints")
            case LinearTarget():
                return v.plan_linear(q, fr3.pose_matrix(target.position, target.orientation))
            case PosePathTarget():
                return v.plan_pose_path(q, [(fr3.pose_matrix(p.position, p.orientation), p.elbow, p.linear)
                                            for p in target.poses])
        raise AssertionError(target)

    async def _preview(self, request: Preview) -> None:
        snap = await self._run(self._io_pool, self.backend.read)
        plan = await self._run(None, self._plan, snap.q, request.target)
        # Thin out for display, always keeping each pose of a pose path and the goal.
        step = max(1, len(plan.waypoints) // _PREVIEW_MAX_WAYPOINTS)
        keep = set(range(0, len(plan.waypoints), step)) | set(plan.keys or []) | {len(plan.waypoints) - 1}
        waypoints = [plan.waypoints[i] for i in sorted(keep)]
        pose_q = [list(plan.waypoints[i]) for i in plan.keys] if plan.keys is not None else None
        await self._result(request.id, "succeeded", q_goal=list(plan.q_goal),
                           waypoints=[list(w) for w in waypoints], pose_q=pose_q)

    async def _move(self, request: Move) -> None:
        self._check_epoch(request.epoch)
        snap = await self._fresh_state()
        plan = await self._run(None, self._plan, snap.q, request.target)
        self._check_epoch(request.epoch)  # a stop may have arrived while planning
        log.info("Move %s start: %s at speed %.2f | %s", request.id, plan.kind, request.speed, self._pose_text())
        await self._begin(_Active(request.id, "move", goal=plan.q_goal, line=plan.line), q_goal=list(plan.q_goal))
        # linear moves too run as their checked joint path (see Validator.plan_linear)
        await self._run(self._arm_pool, self.backend.move_joints, plan.waypoints, request.speed)
        self._mark_dispatched(request.id)

    async def _jog(self, request: Jog) -> None:
        # A refresh must never move the arm again once its jog is stopping or has ended (e.g. after a stop):
        # it is dropped without a result, the jog has (or will get) its single final result.
        active = self._active
        if active is not None and active.id == request.id and active.kind == "jog" and active.stopping is not None:
            return
        if request.id in self._ended_jogs:
            return
        self._check_epoch(request.epoch)
        expected = 7 if request.mode == "joint" else 6
        if len(request.velocity) != expected:
            raise Rejected("invalid_request", f"{request.mode} jog needs {expected} velocity values.")
        ttl = min(request.ttl_ms, self.cfg.policy.max_jog_ttl_ms)
        horizon = ttl / 1000 + 1 / self.cfg.server.state_rate_hz
        refresh = self._active is not None and self._active.id == request.id and self._active.kind == "jog"
        snap = await self._fresh_state()
        velocity = np.array(request.velocity)
        try:
            if request.mode == "joint":
                dq = self.validator.limit_joint_jog(snap.q, velocity, horizon)
                if np.any(velocity != 0) and not np.any(dq != 0):
                    raise Rejected("joint_limits", "Jog direction is blocked by the joint operating range.")
            else:
                twist = self.validator.limit_cartesian_jog(snap.q, velocity, horizon)
        except Rejected as r:
            if not refresh:
                raise
            # The jog was already accepted: end it with a single final status.
            self.epoch += 1
            await self._halt(self._active, r.code, r.message)
            return
        self._check_epoch(request.epoch)
        if not refresh:
            log.info("Jog %s start: %s velocity %s, ttl %d ms | %s", request.id, request.mode,
                     np.round(velocity, 3).tolist(), ttl, self._pose_text())
            await self._begin(_Active(request.id, "jog", jog_mode=request.mode))
        if request.mode == "joint":
            await self._run(self._arm_pool, self.backend.jog_joints, dq, ttl)
        else:
            await self._run(self._arm_pool, self.backend.jog_cartesian, twist, ttl)
        self._mark_dispatched(request.id)

    async def _gripper(self, request: Gripper) -> None:
        self._check_epoch(request.epoch)
        if self.backend.gripper is None:
            raise Rejected("gripper_unavailable", "No gripper is configured.")
        if self._gripper_command is not None:
            raise Rejected("busy", f"Gripper is executing {self._gripper_command}.")
        max_width = self.backend.gripper_max_width
        if request.action == "move" and (request.width is None or request.width > max_width):
            raise Rejected("invalid_request", f"move needs a width between 0 and {max_width:.3f} m.")
        if request.width is not None and request.width > max_width:
            raise Rejected("invalid_request", f"width exceeds {max_width:.3f} m.")
        force = request.force if request.force is not None else 20.0
        if force > self.cfg.policy.max_gripper_force:
            raise Rejected("not_allowed", f"force exceeds {self.cfg.policy.max_gripper_force} N.")
        self._gripper_command, self._gripper_stopped = request.id, False
        await self._result(request.id, "accepted")
        ok, error = False, None
        try:
            if not self._gripper_stopped:  # a stop may have arrived while accepting
                ok = await self._run(self._grip_pool, self.backend.gripper_command,
                                     request.action, request.width, request.speed, force)
        except Exception as e:  # libfranka gripper exceptions
            error = str(e)
        finally:
            self._gripper_command = None
        if self._gripper_stopped:
            await self._result(request.id, "aborted", "stopped")
        elif ok:
            await self._result(request.id, "succeeded")
        else:
            await self._result(request.id, "aborted", "gripper_failed",
                               error or ("No object grasped." if request.action == "grasp" else None))

    async def _recover(self, request: Recover) -> None:
        self._check_epoch(request.epoch)
        await self._result(request.id, "accepted")
        ok = await self._run(self._arm_pool, self.backend.recover)
        self.epoch += 1
        self._in_error = not ok
        log.warning("Explicit error recovery requested: %s", "succeeded" if ok else "FAILED")
        await self._result(request.id, "succeeded" if ok else "aborted", None if ok else "recovery_failed")

    # --- active command bookkeeping --------------------------------------------

    async def _begin(self, active: _Active, **result_fields) -> None:
        if self._active is not None:
            if self._active.stopping is not None:
                await self._finish("aborted", *self._active.stopping)
            else:
                await self._finish("preempted")
        self._active = active
        await self._result(active.id, "accepted", **result_fields)

    def _mark_dispatched(self, command_id: str) -> None:
        if self._active is not None and self._active.id == command_id:
            self._active.dispatched = True

    async def _finish(self, status: str, code: str | None = None, message: str | None = None,
                      final_error: float | None = None) -> None:
        active, self._active = self._active, None
        if active is not None:
            if active.kind == "jog":
                self._ended_jogs.append(active.id)
            log.info("%s %s %s%s | %s", active.kind.capitalize(), active.id, status,
                     f" ({code}: {message})" if message else f" ({code})" if code else "", self._pose_text())
            await self._result(active.id, status, code, message, final_error=final_error)

    async def _stop_arm(self) -> None:
        await self._run(self._arm_pool, self.backend.stop)

    async def _halt(self, active: _Active | None, code: str, message: str | None) -> None:
        """Bring the arm to rest, then end ``active`` (if still current) as aborted.

        The final result is sent only once the arm is at rest, so a client can rely
        on it; the epoch must already have been incremented by the caller.
        """
        if active is not None and active.stopping is None:
            active.stopping = (code, message)
        await self._stop_arm()
        if active is not None and self._active is active:
            await self._finish("aborted", *active.stopping)

    async def _stop(self, code: str) -> None:
        self.epoch += 1
        if self._gripper_command is not None:
            self._gripper_stopped = True
            # Never wait for the gripper here: the arm must stop first. The stopped
            # gripper command reports its own end.
            self._spawn(self._halt_gripper(self._gripper_command))
        await self._halt(self._active, code, _STOP_MESSAGES.get(code))

    async def _halt_gripper(self, command_id: str) -> None:
        """Stop the gripper until its command has ended: a stop can overtake the command it is meant for."""
        deadline = time.monotonic() + _GRIPPER_STOP_TIMEOUT_S
        while self._gripper_command == command_id:
            try:
                await self._run(self._grip_stop_pool, self.backend.gripper_stop)
            except Exception:
                log.exception("Gripper stop failed")
            if time.monotonic() > deadline:
                log.error("Gripper command %s has not ended %.0f s after the stop", command_id, _GRIPPER_STOP_TIMEOUT_S)
                return
            await asyncio.sleep(_GRIPPER_STOP_RETRY_S)

    def _spawn(self, coro) -> None:
        task = asyncio.create_task(coro)
        self._tasks.add(task)
        task.add_done_callback(self._tasks.discard)

    # --- state loop ---------------------------------------------------------------

    async def run_state_loop(self) -> None:
        """Ticks on a fixed schedule (no drift); a late tick is not followed by a burst."""
        period = 1.0 / self.cfg.server.state_rate_hz
        if self.backend.gripper is not None:
            self._spawn(self._gripper_state_loop())
        next_tick = time.monotonic()
        last_start: float | None = None
        late, late_max, late_logged = 0, 0.0, 0.0
        failing_since: float | None = None
        try:
            while True:
                start = time.monotonic()
                if last_start is not None:
                    gap = start - last_start
                    self.max_tick_gap = max(self.max_tick_gap, gap)
                    if gap > _LATE_TICK_FACTOR * period:
                        late, late_max = late + 1, max(late_max, gap)
                    if late and start - late_logged > _LATE_LOG_INTERVAL_S:
                        log.warning("State loop late %d time(s); longest gap %.0f ms (period %.0f ms)",
                                    late, late_max * 1000, period * 1000)
                        late, late_max, late_logged = 0, 0.0, start
                last_start = start
                try:
                    await self._tick()
                    failing_since = None
                except Exception as e:
                    if failing_since is None:
                        failing_since = start
                        log.exception("State loop iteration failed")
                    if start - failing_since >= _ROBOT_LOST_S:
                        # Without state there is no monitoring: don't pretend to be a working driver.
                        raise RobotConnectionLost(
                            f"robot state unreadable for {start - failing_since:.1f} s: {e}") from e
                next_tick = max(next_tick + period, time.monotonic())
                await asyncio.sleep(next_tick - time.monotonic())
        finally:
            for task in list(self._tasks):
                task.cancel()

    async def _gripper_state_loop(self) -> None:
        """Gripper state at 5 Hz, off the state loop (reads block on hardware)."""
        while True:
            if self._gripper_command is None:
                try:
                    self._gripper_state = await self._run(self._grip_pool, self.backend.gripper_state)
                except Exception:
                    log.exception("Gripper state read failed")
            await asyncio.sleep(_GRIPPER_STATE_PERIOD_S)

    def _read_and_poll(self):
        return self.backend.read(), self.backend.poll()

    async def _tick(self) -> None:
        snap, status = await self._run(self._io_pool, self._read_and_poll)
        self._snapshot = snap

        if snap.has_errors and not self._in_error:
            self._in_error = True
            self.epoch += 1
            log.error("Robot error: %s", snap.errors)
            await self._finish("aborted", "robot_error", snap.errors)
            if self.cfg.policy.recovery == "automatic":
                ok = await self._run(self._arm_pool, self.backend.recover)
                self.epoch += 1
                self._in_error = not ok
                log.warning("Automatic recovery (simulation): %s", ok)
        elif not snap.has_errors:
            self._in_error = False

        active = self._active
        if active is not None and active.dispatched and active.stopping is None:
            # A finished motion is finished: settling around its goal is not a violation.
            violation, code = (self.validator.monitor(snap.q, snap.dq) if status.running else None), None
            if violation:
                code = "joint_limits" if violation.startswith("joint") else "workspace"
            elif active.line is not None:
                deviation = self.validator.line_deviation(snap.q, active.line)
                if deviation > self.cfg.policy.max_path_deviation:
                    violation = f"the tool left the straight line by {deviation * 1000:.0f} mm"
                    code = "path_deviation"
            if violation:
                log.warning("Runtime monitor stop: %s", violation)
                self.epoch += 1
                active.stopping = (code, f"Stopped: {violation}.")
                self._spawn(self._halt(active, *active.stopping))  # don't block the state loop
            elif not status.running and self._active is active:
                if status.error:
                    await self._finish("aborted", "robot_error", status.error)
                elif active.kind == "jog":
                    await self._finish("succeeded", "expired")
                else:
                    await self._finish("succeeded", final_error=float(np.max(np.abs(snap.q - active.goal))))
        elif status.error:
            log.warning("Motion error without active command: %s", status.error)

        await self._emit(self._state_message(snap))

    def _state_message(self, snap: Snapshot) -> State:
        self._seq += 1
        if snap.has_errors:
            mode = "error"
        elif self._active is not None:
            mode = "jogging" if self._active.kind == "jog" else "moving"
        else:
            mode = snap.robot_mode if snap.robot_mode in ("guiding", "user_stopped") else "idle"
        grip = self._gripper_state
        # From the measured q, not O_T_EE: franky-sim reports O_T_EE for the commanded joints,
        # ahead of q while moving. On the robot both agree (startup checks F_T_EE against ours).
        tcp = fr3.forward(snap.q, self.validator.tcp)
        return State(
            seq=self._seq, time=time.time(), epoch=self.epoch, mode=mode,
            q=list(snap.q), dq=list(snap.dq), tcp_position=list(tcp[:3, 3]),
            tcp_orientation=list(fr3.matrix_to_quaternion(tcp[:3, :3])), elbow=snap.elbow,
            gripper_width=None if grip is None else grip.width,
            gripper_grasped=None if grip is None else grip.grasped,
            active_command=None if self._active is None else self._active.id,
            error=snap.errors)

    # --- helpers --------------------------------------------------------------------

    def _pose_text(self) -> str:
        """The latest measured pose for the log: TCP, heights above the table, joints."""
        snap = self._snapshot
        if snap is None:
            return "pose unknown"
        table = self.cfg.workspace.table_height
        tcp = fr3.forward(snap.q, self.validator.tcp)[:3, 3]
        hand = self.validator.lowest_hand_z(snap.q)
        hand_text = "" if hand is None else f", gripper {(hand - table) * 1000:.0f} mm"
        return (f"TCP ({tcp[0]:.3f}, {tcp[1]:.3f}, {tcp[2]:.3f}) m, above table: TCP {(tcp[2] - table) * 1000:.0f} mm"
                f"{hand_text}; q {np.round(snap.q, 3).tolist()}")

    async def _run(self, pool, fn, *args):
        return await asyncio.get_running_loop().run_in_executor(pool, fn, *args)

    async def _result(self, command_id, status, code=None, message=None, **fields) -> None:
        await self._emit(Result(id=command_id, status=status, code=code, message=message, **fields))

    async def _emit(self, message) -> None:
        """Queue a message for the client, in order; an unsent state gives way to a newer one."""
        if self._send is None:
            return
        is_state = isinstance(message, State)
        if is_state and self._outbox and self._outbox[-1][0]:
            self._outbox.pop()
        self._outbox.append((is_state, message.model_dump_json()))
        self._outbox_filled.set()

    async def _send_loop(self, send: Callable[[str], Awaitable[None]]) -> None:
        while True:
            while self._outbox:
                _, text = self._outbox.popleft()
                try:
                    await send(text)
                except Exception as e:  # connection closing; detach() handles the rest
                    log.debug("Send failed: %s", e)
            self._outbox_filled.clear()
            await self._outbox_filled.wait()


def _raw_id(raw: str | bytes) -> str | None:
    try:
        value = json.loads(raw).get("id")
        return value if isinstance(value, str) else None
    except (ValueError, AttributeError):
        return None
