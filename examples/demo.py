"""Guided demo of the FR3 driver: a client that uses the driver the way HANDZONe will.

Run the driver with the simulator and its 3D viewer in one terminal:

    env -u LD_LIBRARY_PATH -u PYTHONPATH uv run handzone-franka --config config/simulation.toml --render

and this demo in a second one:

    env -u LD_LIBRARY_PATH -u PYTHONPATH uv run python examples/demo.py

Add --step to wait for Enter before each part. The demo refuses to run against a
driver that reports a physical robot unless --allow-physical is given: it moves
the arm and is written for the simulator.
"""

from __future__ import annotations

import argparse
import asyncio
import itertools
import json
import math
import sys
import time
from pathlib import Path

from websockets.asyncio.client import connect
from websockets.exceptions import ConnectionClosed

ROOT = Path(__file__).resolve().parents[1]
READY = [0.0, -math.pi / 4, 0.0, -3 * math.pi / 4, 0.0, math.pi / 2, math.pi / 4]


def recorded_poses() -> dict[str, list[float]]:
    """Joint configurations [rad] recorded on the physical FR3 (tests/fixtures)."""
    data = json.loads((ROOT / "tests" / "fixtures" / "recorded_poses.json").read_text())
    return {name: [math.radians(d) for d in pose["joint_deg"]] for name, pose in data["poses"].items()}


class DriverClient:
    """Minimal driver-protocol client: keeps the latest state and collects results by command id."""

    def __init__(self, url: str):
        self.url = url
        self.description: dict | None = None
        self.state: dict | None = None
        self.results: dict[str, list[dict]] = {}
        self._changed = asyncio.Event()
        self._ids = itertools.count(1)

    async def __aenter__(self) -> DriverClient:
        self.ws = await connect(self.url)
        self._reader = asyncio.create_task(self._read())
        await self._until(lambda: self.description is not None and self.state is not None, 10)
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
                elif msg["type"] == "result":
                    self.results.setdefault(msg.get("id") or "", []).append(msg)
                self._changed.set()
        except ConnectionClosed:
            pass
        self._changed.set()

    async def _until(self, predicate, timeout: float) -> None:
        deadline = time.monotonic() + timeout
        while not predicate():
            if self.ws.state.name == "CLOSED":
                raise SystemExit("The driver closed the connection.")
            remaining = deadline - time.monotonic()
            if remaining <= 0:
                raise TimeoutError("no answer from the driver")
            self._changed.clear()
            try:
                await asyncio.wait_for(self._changed.wait(), remaining)
            except TimeoutError:
                pass

    @property
    def epoch(self) -> int:
        return self.state["epoch"]

    def new_id(self, prefix: str) -> str:
        return f"{prefix}{next(self._ids)}"

    async def send(self, message: dict) -> None:
        await self.ws.send(json.dumps(message))

    async def first_result(self, command_id: str, timeout: float = 10) -> dict:
        await self._until(lambda: command_id in self.results, timeout)
        return self.results[command_id][0]

    async def final_result(self, command_id: str, timeout: float = 60) -> dict:
        final = ("succeeded", "aborted", "preempted", "rejected")
        await self._until(lambda: any(r["status"] in final for r in self.results.get(command_id, [])), timeout)
        return next(r for r in self.results[command_id] if r["status"] in final)

    async def command(self, message: dict, timeout: float = 60) -> dict:
        """Sends a command and returns its final result."""
        message.setdefault("id", self.new_id(message["type"][0]))
        if message["type"] not in ("stop", "preview"):
            message["epoch"] = self.epoch
        await self.send(message)
        return await self.final_result(message["id"], timeout)

    async def move_joints(self, q: list[float], speed: float) -> dict:
        return await self.command({"type": "move", "speed": speed, "target": {"kind": "joints", "q": q}})

    async def move_linear(self, position: list[float], speed: float) -> dict:
        """Straight TCP line to position, keeping the current orientation."""
        orientation = self.state["tcp_orientation"]
        target = {"kind": "linear", "position": position, "orientation": orientation}
        return await self.command({"type": "move", "speed": speed, "target": target})

    async def gripper(self, action: str, **fields) -> dict:
        return await self.command({"type": "gripper", "action": action, **fields})


def show(label: str, result: dict) -> None:
    text = f"  {label}: {result['status']}"
    if result.get("code"):
        text += f" ({result['code']})"
    if result.get("message"):
        text += f": {result['message']}"
    print(text)


def tcp(client: DriverClient) -> str:
    x, y, z = client.state["tcp_position"]
    return f"TCP at x={x * 1000:.0f} y={y * 1000:.0f} z={z * 1000:.0f} mm"


async def part(title: str, step: bool) -> None:
    print(f"\n== {title}")
    if step:
        await asyncio.to_thread(input, "   (Enter to continue) ")


async def demo(url: str, speed: float, step: bool, allow_physical: bool) -> None:
    poses = recorded_poses()
    async with DriverClient(url) as robot:
        d = robot.description
        print(f"Connected: {d['model']}, {d['session_kind']} session, protocol {d['protocol_version']}, "
              f"max dynamics {d['max_dynamics_factor']:.0%}, epoch {robot.epoch}")
        if d["session_kind"] == "physical" and not allow_physical:
            raise SystemExit("This driver controls a physical robot. The demo is meant for the simulator; "
                             "refusing to move (see --allow-physical).")
        if robot.state["mode"] == "error":
            show("recover", await robot.command({"type": "recover"}))

        await part("1. Joint move to the ready pose, open the gripper", step)
        show("move to ready", await robot.move_joints(READY, speed))
        if "gripper" in d["capabilities"]:
            show("gripper home", await robot.gripper("home"))
        print(f"  {tcp(robot)}")

        await part("2. Pick and place with the configurations recorded on the real FR3", step)
        show("joint move above the cube", await robot.move_joints(poses["Pick_Approach"], speed))
        above = robot.state["tcp_position"]
        grasp_height = 0.020
        show("straight down", await robot.move_linear([above[0], above[1], grasp_height], speed * 0.5))
        print(f"  {tcp(robot)}")
        if "gripper" in d["capabilities"]:
            result = await robot.gripper("grasp", force=20)  # no width: grasp whatever is there
            show("grasp", result)
            if result["status"] != "succeeded":
                print("  (expected: there is no cube in the simulator, and the driver reports that"
                      " nothing was grasped instead of pretending)")
        show("straight up", await robot.move_linear(above, speed * 0.5))
        show("joint move above the place position", await robot.move_joints(poses["Place_Approach"], speed))
        place_above = robot.state["tcp_position"]
        show("straight down", await robot.move_linear([place_above[0], place_above[1], grasp_height], speed * 0.5))
        if "gripper" in d["capabilities"]:
            show("open", await robot.gripper("open"))
        show("straight up", await robot.move_linear(place_above, speed * 0.5))

        await part("3. Joint path: several waypoints in one smooth motion (how Grasshopper programs run)", step)
        path = [READY, poses["Pick_Approach"], poses["Place_Approach"], READY]
        start = time.monotonic()
        result = await robot.command({"type": "move", "speed": speed,
                                      "target": {"kind": "joint_path", "waypoints": path}})
        show(f"path through {len(path)} waypoints as one motion ({time.monotonic() - start:.1f} s)", result)

        await part("4. Jogging with a deadman: the arm moves only while commands keep arriving", step)
        jog_id = robot.new_id("j")
        jog = {"type": "jog", "id": jog_id, "epoch": robot.epoch, "mode": "cartesian",
               "velocity": [0.0, 0.08, 0.0, 0.0, 0.0, 0.0], "ttl_ms": 200}
        print(f"  holding the jog button for 2 s (refresh every 50 ms), {tcp(robot)}")
        end = time.monotonic() + 2.0
        while time.monotonic() < end:
            await robot.send(jog)
            await asyncio.sleep(0.05)
        print("  button released: no more refreshes")
        show("jog", await robot.final_result(jog_id))
        print(f"  {tcp(robot)}")

        await part("5. Commands the driver refuses (nothing moves)", step)
        x, y, _ = robot.state["tcp_position"]
        show("straight line into the table", await robot.move_linear([x, y, -0.05], speed))
        outside = list(READY)
        outside[3] = 0.5  # joint 4 must stay below about -0.07 rad
        show("joint 4 outside its range", await robot.move_joints(outside, speed))
        stale = {"type": "move", "id": robot.new_id("m"), "epoch": robot.epoch - 1, "speed": speed,
                 "target": {"kind": "joints", "q": READY}}
        await robot.send(stale)
        show("command from before the last stop (old epoch)", await robot.final_result(stale["id"]))

        await part("6. Stop in the middle of a motion", step)
        move_id = robot.new_id("m")
        await robot.send({"type": "move", "id": move_id, "epoch": robot.epoch, "speed": min(speed, 0.3),
                          "target": {"kind": "joints", "q": poses["Place_Approach"]}})
        await robot.first_result(move_id)
        await asyncio.sleep(1.0)
        epoch_before = robot.epoch
        print(f"  stopping, {tcp(robot)}")
        show("stop", await robot.command({"type": "stop"}))
        show("the interrupted move", await robot.final_result(move_id))
        await robot._until(lambda: robot.epoch > epoch_before, 5)
        print(f"  epoch {epoch_before} -> {robot.epoch}: anything sent before the stop can no longer run")

        await part("7. Back to the ready pose", step)
        show("move to ready", await robot.move_joints(READY, speed))
        print("\nDemo finished.")


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--url", default="ws://localhost:8765", help="driver address (default %(default)s)")
    parser.add_argument("--speed", type=float, default=0.5,
                        help="fraction of the driver's maximum dynamics, 0..1 (default %(default)s)")
    parser.add_argument("--step", action="store_true", help="wait for Enter before each part")
    parser.add_argument("--allow-physical", action="store_true",
                        help="also run against a physical robot (only with a supervised, cleared workspace)")
    args = parser.parse_args()
    if not 0 < args.speed <= 1:
        parser.error("--speed must be in (0, 1]")
    try:
        asyncio.run(demo(args.url, args.speed, args.step, args.allow_physical))
    except (ConnectionRefusedError, OSError) as error:
        print(f"Cannot reach the driver at {args.url} ({error}). Is it running?", file=sys.stderr)
        return 1
    except KeyboardInterrupt:
        print("\nInterrupted. Closing the connection makes the driver stop the arm.", file=sys.stderr)
        return 130
    return 0


if __name__ == "__main__":
    sys.exit(main())
