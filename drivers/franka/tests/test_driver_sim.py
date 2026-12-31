"""End-to-end tests: WebSocket client -> driver -> franky -> franky-sim (MuJoCo).

These exercise the driver exactly as the HANDZONe server will use it.
"""

from __future__ import annotations

import asyncio
import json
import logging
import socket
import threading
import time
import uuid

import numpy as np
import pytest
from conftest import READY, ROOT
from websockets.asyncio.client import connect
from websockets.exceptions import ConnectionClosed

from handzone_franka import config, fr3
from handzone_franka.backend import FrankyBackend
from handzone_franka.config import ServerConfig
from handzone_franka.driver import Driver
from handzone_franka.server import run
from handzone_franka.sim import simulator
from handzone_franka.validation import Validator

pytestmark = pytest.mark.sim
FINAL = {"succeeded", "aborted", "preempted", "rejected"}
_SERVED: dict = {}  # the running Driver, for tests that inspect or patch it


@pytest.fixture(scope="module")
def driver_url(sim_config):
    with socket.socket() as s:
        s.bind(("127.0.0.1", 0))
        port = s.getsockname()[1]
    cfg = sim_config.model_copy(update={"server": ServerConfig(port=port)})
    started, holder = threading.Event(), {}

    def serve():
        with simulator() as host:
            backend = FrankyBackend(host, max_dynamics_factor=cfg.policy.max_dynamics_factor,
                                    torque_threshold=20.0, force_threshold=30.0, gripper=True)
            loop = asyncio.new_event_loop()
            holder["loop"] = loop

            async def main():
                ready = asyncio.Event()
                holder["task"] = asyncio.current_task()
                driver = Driver(cfg, backend)
                _SERVED["driver"] = driver
                server = asyncio.create_task(run(driver, "127.0.0.1", port, ready))
                await ready.wait()
                started.set()
                await server

            try:
                loop.run_until_complete(main())
            except asyncio.CancelledError:
                pass

    thread = threading.Thread(target=serve, daemon=True)
    thread.start()
    assert started.wait(60), "driver did not start"
    yield f"ws://127.0.0.1:{port}"
    holder["loop"].call_soon_threadsafe(holder["task"].cancel)
    thread.join(10)


class Client:
    def __init__(self, url: str):
        self.url = url
        self.events: list[dict] = []
        self.description: dict | None = None
        self.state: dict | None = None
        self._new = asyncio.Event()

    async def __aenter__(self) -> Client:
        self.ws = await connect(self.url)
        self._reader = asyncio.create_task(self._read())
        await self.wait_for(lambda: self.description is not None and self.state is not None)
        return self

    async def __aexit__(self, *exc) -> None:
        await self.ws.close()
        self._reader.cancel()

    async def _read(self) -> None:
        try:
            async for raw in self.ws:
                msg = json.loads(raw)
                if msg["type"] == "description":
                    self.description = msg
                elif msg["type"] == "state":
                    self.state = msg
                else:
                    self.events.append(msg)
                self._new.set()
        except ConnectionClosed:
            pass

    async def wait_for(self, predicate, timeout: float = 30.0):
        deadline = time.monotonic() + timeout
        while not predicate():
            self._new.clear()
            remaining = deadline - time.monotonic()
            assert remaining > 0, "timed out"
            try:
                await asyncio.wait_for(self._new.wait(), remaining)
            except TimeoutError:
                pass

    @property
    def epoch(self) -> int:
        return self.state["epoch"]

    async def send(self, msg: dict) -> str:
        msg.setdefault("id", uuid.uuid4().hex[:8])
        if msg["type"] in ("move", "jog", "gripper", "recover"):
            msg.setdefault("epoch", self.epoch)
        await self.ws.send(json.dumps(msg))
        return msg["id"]

    def results(self, command_id: str) -> list[dict]:
        return [e for e in self.events if e.get("id") == command_id]

    async def final(self, command_id: str, timeout: float = 30.0) -> dict:
        await self.wait_for(lambda: any(r["status"] in FINAL for r in self.results(command_id)), timeout)
        return next(r for r in self.results(command_id) if r["status"] in FINAL)

    async def move(self, target: dict, **kw) -> dict:
        return await self.final(await self.send({"type": "move", "target": target, **kw}))

    async def settle(self, seconds: float = 0.5) -> None:
        await asyncio.sleep(seconds)

    def q(self) -> np.ndarray:
        return np.array(self.state["q"])


def scenario(fn):
    """Run an async test body with a fresh client that starts at READY."""
    def wrapper(driver_url):
        async def body():
            async with Client(driver_url) as c:
                r = await c.move({"kind": "joints", "q": list(READY)}, speed=1.0)
                assert r["status"] == "succeeded", r
                await c.settle(0.3)
                await fn(c)
        asyncio.run(body())
    wrapper.__name__ = fn.__name__
    return wrapper


@scenario
async def test_description_and_state_stream(c: Client):
    d = c.description
    assert d["model"] == "franka_research_3" and d["session_kind"] == "simulated" and d["dof"] == 7
    assert d["rehearsal"] is False
    assert {"move.pose", "jog.joint", "gripper", "elbow"} <= set(d["capabilities"])
    assert np.all(np.array(d["limits"]["q_max"]) < fr3.Q_MAX)
    first = c.state["seq"]
    await asyncio.sleep(1.0)
    assert c.state["seq"] - first >= 40  # about 50 Hz
    assert c.state["mode"] == "idle"


@scenario
async def test_move_to_joints(c: Client):
    goal = READY + [0.4, 0.2, -0.3, 0.3, 0.2, -0.2, 0.5]
    cid = await c.send({"type": "move", "target": {"kind": "joints", "q": list(goal)}, "speed": 1.0})
    result = await c.final(cid)
    assert [r["status"] for r in c.results(cid)] == ["accepted", "succeeded"]
    assert np.allclose(c.results(cid)[0]["q_goal"], goal)
    assert result["final_error"] < 0.05
    await c.settle()
    assert np.max(np.abs(c.q() - goal)) < 0.01


@scenario
async def test_move_to_pose_uses_ik(c: Client):
    tcp = fr3.forward(READY)
    position = tcp[:3, 3] + [0.1, -0.15, -0.2]
    orientation = list(fr3.matrix_to_quaternion(tcp[:3, :3]))
    result = await c.move({"kind": "pose", "position": list(position), "orientation": orientation}, speed=1.0)
    assert result["status"] == "succeeded", result
    await c.settle()
    assert np.linalg.norm(np.array(c.state["tcp_position"]) - position) < 0.005


@scenario
async def test_linear_move(c: Client):
    tcp = fr3.forward(READY)
    position = tcp[:3, 3] + [0.0, 0.0, -0.1]
    orientation = list(fr3.matrix_to_quaternion(tcp[:3, :3]))
    result = await c.move({"kind": "linear", "position": list(position), "orientation": orientation}, speed=1.0)
    assert result["status"] == "succeeded", result
    await c.settle()
    assert np.linalg.norm(np.array(c.state["tcp_position"]) - position) < 0.005


@scenario
async def test_linear_move_stays_on_its_line(c: Client):
    # This straight descent made the arm swing ~200 mm off the line when it was sent to the
    # simulator as a Cartesian command; it now runs as the checked joint path.
    poses = json.loads((ROOT / "tests/fixtures/recorded_poses.json").read_text())["poses"]
    q_approach = np.radians(poses["Place_Approach"]["joint_deg"])
    assert (await c.move({"kind": "joints", "q": list(q_approach)}, speed=1.0))["status"] == "succeeded"
    await c.settle()
    start = np.array(c.state["tcp_position"])
    goal = np.array([start[0], start[1], 0.035])  # the fingertips end 11.6 mm below the TCP
    command_id = await c.send({"type": "move", "speed": 0.5, "target": {
        "kind": "linear", "position": list(goal), "orientation": c.state["tcp_orientation"]}})
    deviation, direction = 0.0, (goal - start) / np.linalg.norm(goal - start)
    while not any(r["status"] in FINAL for r in c.results(command_id)):
        r = np.array(c.state["tcp_position"]) - start
        deviation = max(deviation, float(np.linalg.norm(r - direction * (r @ direction))))
        await asyncio.sleep(0.01)
    result = await c.final(command_id)
    assert result["status"] == "succeeded", result
    assert deviation < 0.005


@scenario
async def test_state_tcp_matches_its_joints_while_moving(c: Client):
    # franky-sim reports O_T_EE for the commanded joints, ~100 ms ahead of the measured q;
    # clients that pose a model from q and compare it with the TCP need both from one sample.
    assert (await c.move({"kind": "joints", "q": list(READY)}, speed=1.0))["status"] == "succeeded"
    await c.settle()
    target = READY.copy()
    target[0] += 0.3
    command_id = await c.send({"type": "move", "speed": 0.5, "target": {"kind": "joints", "q": list(target)}})
    worst, moving = 0.0, 0
    while not any(r["status"] in FINAL for r in c.results(command_id)):
        s = c.state
        if abs(s["dq"][0]) > 0.05:
            moving += 1
            worst = max(worst, float(np.linalg.norm(fr3.forward(np.array(s["q"]))[:3, 3] - s["tcp_position"])))
        await asyncio.sleep(0.02)
    assert (await c.final(command_id))["status"] == "succeeded"
    assert moving > 5
    assert worst < 1e-6


@scenario
async def test_joint_path_through_recorded_poses(c: Client):
    from conftest import ROOT
    poses = json.loads((ROOT / "tests/fixtures/recorded_poses.json").read_text())["poses"]
    path = [list(np.radians(p["joint_deg"])) for p in poses.values()]
    result = await c.move({"kind": "joint_path", "waypoints": path}, speed=1.0)
    assert result["status"] == "succeeded", result
    await c.settle()
    assert np.max(np.abs(c.q() - path[-1])) < 0.01


@scenario
async def test_speed_scales_with_session_policy(c: Client):
    goal = READY + [1.0, 0.5, 0, 0, 0, 0, 0]
    peak = np.zeros(7)
    cid = await c.send({"type": "move", "target": {"kind": "joints", "q": list(goal)}, "speed": 0.4})
    while not any(r["status"] in FINAL for r in c.results(cid)):
        peak = np.maximum(peak, np.abs(c.state["dq"]))
        await asyncio.sleep(0.005)
    ratio = peak / fr3.DQ_MAX
    # policy 0.5 x speed 0.4 = 20 % of the FR3 limits (small margin for tracking dynamics)
    assert np.max(ratio) < 0.21
    assert np.max(ratio) > 0.15


@scenario
async def test_invalid_and_unsafe_requests_are_rejected(c: Client):
    bad = READY.copy()
    bad[3] = -2.95
    r = await c.move({"kind": "joints", "q": list(bad)})
    assert (r["status"], r["code"]) == ("rejected", "joint_limits")

    r = await c.move({"kind": "pose", "position": [0.85, 0.8, 1.1], "orientation": [1, 0, 0, 0]})  # beyond reach
    assert (r["status"], r["code"]) == ("rejected", "unreachable")

    r = await c.move({"kind": "joints", "q": list(READY)}, epoch=c.epoch - 1)
    assert (r["status"], r["code"]) == ("rejected", "stale_epoch")

    cid = await c.send({"type": "move", "target": {"kind": "joints", "q": [0, 0]}})
    r = await c.final(cid)
    assert (r["status"], r["code"]) == ("rejected", "invalid_request")
    assert c.state["mode"] == "idle"


@scenario
async def test_preview_does_not_move(c: Client):
    tcp = fr3.forward(READY)
    target = {"kind": "linear", "position": list(tcp[:3, 3] + [0.1, 0, -0.1]),
              "orientation": list(fr3.matrix_to_quaternion(tcp[:3, :3]))}
    q_before = c.q()
    r = await c.final(await c.send({"type": "preview", "target": target}))
    assert r["status"] == "succeeded" and len(r["waypoints"]) >= 2 and len(r["q_goal"]) == 7
    await c.settle(0.3)
    assert np.max(np.abs(c.q() - q_before)) < 0.005


@scenario
async def test_new_move_preempts_the_running_one(c: Client):
    first = await c.send({"type": "move", "target": {"kind": "joints", "q": list(READY + [1.2, 0, 0, 0, 0, 0, 0])},
                          "speed": 0.3})
    await asyncio.sleep(0.5)
    goal = READY + [-0.4, 0.2, 0, 0, 0, 0, 0]
    second = await c.send({"type": "move", "target": {"kind": "joints", "q": list(goal)}, "speed": 0.5})
    assert (await c.final(first))["status"] == "preempted"
    assert (await c.final(second))["status"] == "succeeded"
    await c.settle()
    assert np.max(np.abs(c.q() - goal)) < 0.01


@scenario
async def test_stop_halts_motion_and_invalidates_old_epoch(c: Client):
    epoch = c.epoch
    goal = READY + [1.5, 0, 0, 0, 0, 0, 0]
    cid = await c.send({"type": "move", "target": {"kind": "joints", "q": list(goal)}, "speed": 0.3})
    await asyncio.sleep(0.8)
    stop = await c.send({"type": "stop"})
    assert (await c.final(stop))["status"] == "succeeded"
    r = await c.final(cid)
    assert (r["status"], r["code"]) == ("aborted", "stopped")
    assert r["message"]  # shown to people in VR
    # Both results are sent only once the arm is at rest.
    q_stopped = c.q()
    await c.settle(0.5)
    assert np.max(np.abs(c.q() - q_stopped)) < 0.005
    assert np.max(np.abs(c.q() - goal)) > 0.3  # short of the goal
    r = await c.move({"kind": "joints", "q": list(READY)}, epoch=epoch)
    assert r["code"] == "stale_epoch"


@scenario
async def test_jog_stops_when_refreshes_stop(c: Client):
    q0 = c.q()
    jog_id = "jog-1"
    for _ in range(20):  # 1 s at 20 Hz
        await c.send({"type": "jog", "id": jog_id, "mode": "joint", "velocity": [0, 0, 0, 0, 0, 0, 0.4],
                      "ttl_ms": 200})
        await asyncio.sleep(0.05)
    assert c.state["mode"] == "jogging"
    t_last = time.monotonic()
    r = await c.final(jog_id, timeout=5)
    assert (r["status"], r["code"]) == ("succeeded", "expired")
    assert time.monotonic() - t_last < 1.0
    await c.settle(0.3)
    q_end = c.q()
    await c.settle(0.5)
    assert np.max(np.abs(c.q() - q_end)) < 0.005
    assert 0.2 < q_end[6] - q0[6] < 0.7
    assert [x["status"] for x in c.results(jog_id)] == ["accepted", "succeeded"]


@scenario
async def test_jog_down_with_a_tilted_gripper_stops_above_the_table(c: Client):
    # 16 Dec: a pendant jog brought the Franka Hand's fingers to the table on the real robot.
    v = Validator(config.load(ROOT / "config/simulation.toml"))
    pose = fr3.forward_frames(READY, v.tcp)[-1].copy()
    pose[:3, 3] = [0.45, 0.0, 0.07]
    t = np.radians(40)
    pose[:3, :3] = pose[:3, :3] @ np.array([[1, 0, 0], [0, np.cos(t), -np.sin(t)], [0, np.sin(t), np.cos(t)]])
    q_start = v.solve_pose(pose, READY, None)
    assert (await c.move({"kind": "joints", "q": list(q_start)}, speed=1.0))["status"] == "succeeded"
    await c.settle()
    jog_id = "jog-down"
    for _ in range(100):  # up to 5 s at 20 Hz, straight down at the physical robot's jog cap
        await c.send({"type": "jog", "id": jog_id, "mode": "cartesian", "velocity": [0, 0, -0.05, 0, 0, 0],
                      "ttl_ms": 200})
        if any(r["status"] in FINAL for r in c.results(jog_id)):
            break
        await asyncio.sleep(0.05)
    r = await c.final(jog_id, timeout=5)
    assert (r["status"], r["code"]) == ("aborted", "workspace"), r
    await c.settle(0.5)
    flange = fr3.forward_frames(c.q(), v.tcp)[fr3.DOF]
    lowest = np.min(v._hand_margins(flange)) + v._hand_floor
    table = v.cfg.workspace.table_height
    assert lowest > table + 0.003, f"gripper {1000 * (lowest - table):.1f} mm above the table"
    assert fr3.forward_frames(c.q(), v.tcp)[-1][2, 3] > lowest + 0.02  # the TCP check alone would allow more


def test_jogs_and_stops_are_logged_with_the_pose(driver_url, caplog):
    caplog.set_level(logging.INFO, logger="handzone_franka.driver")

    async def body():
        async with Client(driver_url) as c:
            for _ in range(4):
                await c.send({"type": "jog", "id": "logged-jog", "mode": "joint",
                              "velocity": [0, 0, 0, 0, 0, 0, 0.2], "ttl_ms": 200})
                await asyncio.sleep(0.05)
            assert (await c.final("logged-jog", timeout=5))["code"] == "expired"
            await c.final(await c.send({"type": "stop", "id": "logged-stop"}))

    asyncio.run(body())
    text = caplog.text
    assert "Jog logged-jog start: joint velocity [0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.2]" in text
    assert "Jog logged-jog succeeded (expired)" in text
    assert "Stop logged-stop requested" in text
    assert "above table: TCP" in text and "gripper" in text


@scenario
async def test_refreshes_after_a_stop_never_restart_the_jog(c: Client):
    # A pendant keeps refreshing until it sees the jog's result; a client may even re-stamp the new epoch.
    jog_id = "jog-stop"
    msg = {"type": "jog", "id": jog_id, "mode": "joint", "velocity": [0.3, 0, 0, 0, 0, 0, 0], "ttl_ms": 200}
    for _ in range(10):
        await c.send(dict(msg))
        await asyncio.sleep(0.05)
    assert c.state["mode"] == "jogging"
    stop_id = await c.send({"type": "stop"})
    for _ in range(30):  # 1.5 s of late refreshes, half with the epoch from before the stop, half with the new one
        await c.send({**msg, "epoch": c.epoch})
        await asyncio.sleep(0.05)
    assert (await c.final(stop_id, timeout=5))["status"] == "succeeded"
    q_after = c.q()
    await c.settle(0.5)
    assert np.max(np.abs(c.q() - q_after)) < 0.005
    assert c.state["mode"] == "idle"
    finals = [r for r in c.results(jog_id) if r["status"] in FINAL]
    assert [(r["status"], r["code"]) for r in finals] == [("aborted", "stopped")]


@scenario
async def test_cartesian_jog_moves_the_tcp(c: Client):
    p0 = np.array(c.state["tcp_position"])
    for _ in range(10):
        await c.send({"type": "jog", "id": "cj", "mode": "cartesian", "velocity": [0, 0.1, 0, 0, 0, 0]})
        await asyncio.sleep(0.05)
    await c.final("cj", timeout=5)
    await c.settle()
    moved = np.array(c.state["tcp_position"]) - p0
    assert 0.03 < moved[1] < 0.12 and abs(moved[0]) < 0.01 and abs(moved[2]) < 0.01


@scenario
async def test_jog_into_a_joint_limit_is_refused(c: Client):
    near = READY.copy()
    near[6] = c.description["limits"]["q_max"][6] - 0.02
    assert (await c.move({"kind": "joints", "q": list(near)}, speed=1.0))["status"] == "succeeded"
    await c.settle()
    r = await c.final(await c.send({"type": "jog", "mode": "joint", "velocity": [0, 0, 0, 0, 0, 0, 0.5]}))
    assert (r["status"], r["code"]) == ("rejected", "joint_limits")


@scenario
async def test_gripper(c: Client):
    async def gripper(**kw):
        return await c.final(await c.send({"type": "gripper", **kw}), timeout=30)

    assert (await gripper(action="home"))["status"] == "succeeded"
    assert (await gripper(action="move", width=0.05))["status"] == "succeeded"
    await asyncio.sleep(0.5)
    assert abs(c.state["gripper_width"] - 0.05) < 0.005
    r = await gripper(action="grasp")  # nothing between the fingers
    assert (r["status"], r["code"]) == ("aborted", "gripper_failed")
    assert (await gripper(action="grasp", force=100.0))["code"] == "not_allowed"
    assert (await gripper(action="open"))["status"] == "succeeded"


@scenario
async def test_grasp_force_defaults_to_the_hands_minimum(c: Client):
    """The Franka Hand's continuous grasping force is 30-70 N, so a grasp that names no force asks for 30 N."""
    backend, forces = _SERVED["driver"].backend, []
    backend.gripper_command = lambda action, width, speed, force: forces.append(force) or True
    try:
        for kw in ({}, {"force": 35.0}):
            r = await c.final(await c.send({"type": "gripper", "action": "grasp", **kw}))
            assert r["status"] == "succeeded"
    finally:
        del backend.gripper_command
    assert forces == [30.0, 35.0]


async def _state_gap(c: Client, seconds: float) -> float:
    """Largest interval between state messages during ``seconds``."""
    times, end = [time.monotonic()], time.monotonic() + seconds
    while time.monotonic() < end:
        seq = c.state["seq"]
        await c.wait_for(lambda seq=seq: c.state["seq"] != seq, timeout=5.0)
        times.append(time.monotonic())
    return float(np.diff(times).max())


@scenario
async def test_stop_interrupts_the_gripper_partway(c: Client):
    for action, width, start in (("move", 0.0, "open"), ("grasp", None, "open"), ("open", None, "closed")):
        first = {"action": "open"} if start == "open" else {"action": "move", "width": 0.0}
        assert (await c.final(await c.send({"type": "gripper", **first})))["status"] == "succeeded"
        cid = await c.send({"type": "gripper", "action": action, "width": width, "speed": 0.05})
        await asyncio.sleep(0.3)
        assert not any(r["status"] in FINAL for r in c.results(cid))
        await c.send({"type": "stop"})
        gap = await _state_gap(c, 0.6)
        r = await c.final(cid, timeout=2)
        assert (r["status"], r["code"]) == ("aborted", "stopped")
        stopped_at = c.state["gripper_width"]
        assert 0.015 < stopped_at < 0.065, f"{action}: width {stopped_at * 1000:.0f} mm"
        await asyncio.sleep(0.6)
        assert abs(c.state["gripper_width"] - stopped_at) < 0.002
        assert gap < 0.1, f"{action}: state gap {gap * 1000:.0f} ms"
    # The gripper still works afterwards.
    assert (await c.final(await c.send({"type": "gripper", "action": "open"}), timeout=5))["status"] == "succeeded"


@scenario
async def test_arm_stops_even_if_the_gripper_stop_hangs(c: Client):
    backend = _SERVED["driver"].backend
    original = backend.gripper_stop
    called = threading.Event()

    def hanging_stop():
        called.set()
        time.sleep(1.5)
        return original()

    assert (await c.final(await c.send({"type": "gripper", "action": "open"})))["status"] == "succeeded"
    backend.gripper_stop = hanging_stop
    try:
        goal = READY + [1.5, 0, 0, 0, 0, 0, 0]
        move = await c.send({"type": "move", "target": {"kind": "joints", "q": list(goal)}, "speed": 0.3})
        await asyncio.sleep(0.6)
        grip = await c.send({"type": "gripper", "action": "move", "width": 0.0, "speed": 0.05})
        await asyncio.sleep(0.2)
        t0 = time.monotonic()
        stop = await c.send({"type": "stop"})
        assert (await c.final(stop))["status"] == "succeeded"
        took = time.monotonic() - t0
        q_stopped = c.q()
        gap = await _state_gap(c, 0.5)
        assert called.is_set()
        assert took < 1.0, f"arm stop took {took:.2f} s"
        assert (await c.final(move))["code"] == "stopped"
        assert np.max(np.abs(c.q() - q_stopped)) < 0.01
        assert gap < 0.1, f"state gap {gap * 1000:.0f} ms"
        assert (await c.final(grip, timeout=5))["code"] == "stopped"
    finally:
        backend.gripper_stop = original
        await asyncio.sleep(1.6)  # let the last hanging stop end


def test_disconnect_stops_motion_and_second_client_is_refused(driver_url):
    async def body():
        async with Client(driver_url) as a:
            assert (await a.move({"kind": "joints", "q": list(READY)}, speed=1.0))["status"] == "succeeded"
            # A second client is refused while the first is connected.
            async with connect(driver_url) as b:
                with pytest.raises(ConnectionClosed) as closed:
                    await b.recv()
                assert closed.value.rcvd.code == 1013
            goal = READY + [1.5, 0, 0, 0, 0, 0, 0]
            await a.send({"type": "move", "target": {"kind": "joints", "q": list(goal)}, "speed": 0.3})
            await asyncio.sleep(0.8)
            old_epoch = a.epoch
        # Connection closed mid-motion: the driver must stop the robot.
        await asyncio.sleep(1.5)
        async with Client(driver_url) as c:
            assert c.epoch > old_epoch
            q1 = c.q()
            await asyncio.sleep(0.5)
            assert np.max(np.abs(c.q() - q1)) < 0.005
            assert np.max(np.abs(c.q() - goal)) > 0.3
    asyncio.run(body())


def test_a_client_that_hangs_is_dropped_and_the_arm_stops(driver_url):
    """A client that stays connected but stops reading and answering pings (e.g. a frozen process)."""
    driver = _SERVED["driver"]

    async def body():
        async with Client(driver_url) as c:
            assert (await c.move({"kind": "joints", "q": list(READY)}, speed=1.0))["status"] == "succeeded"
            goal = READY + [2.0, 0, 0, 0, 0, 0, 0]
            await c.send({"type": "move", "target": {"kind": "joints", "q": list(goal)}, "speed": 0.1})
            await asyncio.sleep(0.5)
            driver.max_tick_gap = 0.0
            c.ws.transport.pause_reading()
            hung = time.monotonic()
            while driver.has_client and time.monotonic() - hung < 14:
                await asyncio.sleep(0.02)
            took = time.monotonic() - hung
            await asyncio.sleep(0.7)
            q1 = driver._snapshot.q
            await asyncio.sleep(0.4)
            assert took < 2.5, f"client dropped after {took:.1f} s"
            assert np.max(np.abs(driver._snapshot.q - q1)) < 0.005
            assert np.max(np.abs(q1 - goal)) > 0.3
            assert driver.max_tick_gap < 0.1, f"state loop gap {driver.max_tick_gap * 1000:.0f} ms"
            c.ws.transport.abort()
    asyncio.run(body())


@scenario
async def test_state_stream_keeps_its_rate_while_gripper_reads_block(c: Client):
    """On hardware a gripper state read blocks until the gripper's next packet."""
    driver = _SERVED["driver"]
    backend = driver.backend
    original = backend.gripper_state

    def slow_gripper_state():
        time.sleep(0.15)
        return original()

    backend.gripper_state = slow_gripper_state
    try:
        times = []
        seq0 = c.state["seq"]
        goal = READY + [0, 0, 0, 0, 0, 0, 0.6]
        cid = await c.send({"type": "move", "target": {"kind": "joints", "q": list(goal)}, "speed": 0.5})
        deadline = time.monotonic() + 2.0
        while time.monotonic() < deadline:
            seq = c.state["seq"]
            await c.wait_for(lambda seq=seq: c.state["seq"] != seq, timeout=1.0)
            times.append(time.monotonic())
        await c.final(cid)
    finally:
        backend.gripper_state = original
    gaps = np.diff(times)
    rate = (c.state["seq"] - seq0) / (times[-1] - times[0] + 1e-9)
    assert gaps.max() < 0.08, f"state gap {gaps.max() * 1000:.0f} ms"
    assert rate > 0.85 * 50, f"state rate {rate:.1f} Hz"


@scenario
async def test_joint_speed_stays_under_the_stated_cap(c: Client):
    """Commanded (dq_d) and measured (dq) speeds stay under FR3 DQ_MAX x session factor x speed.

    franky executes its plan up to ~6 % fast in franky-sim (randomly, run to run) and the
    simulated arm overshoots that again while tracking, hence the planning margin.
    """
    backend = _SERVED["driver"].backend
    speed = 0.6
    cap = fr3.DQ_MAX * _SERVED["driver"].cfg.policy.max_dynamics_factor * speed
    commanded, measured = np.zeros(7), np.zeros(7)
    goal = READY + [0.5, -0.3, 0.4, 0.3, -0.5, 0.4, 0.8]
    cid = await c.send({"type": "move", "target": {"kind": "joints", "q": list(goal)}, "speed": speed})
    while not any(r["status"] in FINAL for r in c.results(cid)):
        s = backend.robot.state
        commanded = np.maximum(commanded, np.abs(s.dq_d))
        measured = np.maximum(measured, np.abs(s.dq))
        await asyncio.sleep(0.002)
    assert (await c.final(cid))["status"] == "succeeded"
    assert np.all(commanded <= cap), f"commanded {np.round(commanded / cap, 3)} of the cap"
    assert np.all(measured <= cap), f"measured {np.round(measured / cap, 3)} of the cap"
    assert np.any(commanded > 0.8 * cap)  # the motion actually used its limits


@scenario
async def test_pose_path_preview_and_move(c: Client):
    tcp = fr3.forward(READY)
    orientation = list(fr3.matrix_to_quaternion(tcp[:3, :3]))
    corners = [tcp[:3, 3] + d for d in ([0.1, 0, 0], [0.1, 0.1, 0], [0, 0.1, -0.05])]
    target = {"kind": "pose_path", "poses": [
        {"position": list(corners[0]), "orientation": orientation},
        {"position": list(corners[1]), "orientation": orientation, "linear": True},
        {"position": list(corners[2]), "orientation": orientation}]}
    assert "move.pose_path" in c.description["capabilities"]
    preview = await c.final(await c.send({"type": "preview", "target": target}))
    assert preview["status"] == "succeeded", preview
    assert len(preview["pose_q"]) == 3 and preview["pose_q"][-1] == preview["q_goal"]
    for q in preview["pose_q"]:
        assert q in preview["waypoints"]
    for q, corner in zip(preview["pose_q"], corners, strict=True):
        assert np.linalg.norm(fr3.forward(np.array(q))[:3, 3] - corner) < 1e-3

    command_id = await c.send({"type": "move", "speed": 1.0, "target": target})
    closest = [np.inf] * 3
    while not any(r["status"] in FINAL for r in c.results(command_id)):
        p = np.array(c.state["tcp_position"])
        closest = [min(d, np.linalg.norm(p - corner)) for d, corner in zip(closest, corners, strict=True)]
        await asyncio.sleep(0.01)
    result = await c.final(command_id)
    assert result["status"] == "succeeded", result
    await c.settle()
    assert np.linalg.norm(np.array(c.state["tcp_position"]) - corners[-1]) < 0.005
    assert max(closest[:2]) < 0.01  # it went through the intermediate poses
