"""Embedded franky-sim (MuJoCo FR3) for development, tests and virtual sessions."""

from __future__ import annotations

from collections.abc import Iterator
from contextlib import contextmanager


def _answer_interrupted_gripper_commands(server_class) -> None:
    """franky-sim 1.0.4 never answers a gripper command that a stop interrupts, so libfranka would
    wait for it forever. Answer it as aborted, a status libfranka defines for gripper commands."""
    from franky_sim.franka_gripper_protocol import GripperCommandStatus
    from franky_sim.franka_server import BaseCommand

    original = server_class.stop
    if getattr(original, "answers_interrupted", False):
        return

    def stop(self, command_id, tcp_socket):
        if self._pending_command_id is not None and self._pending_tcp_socket is not None:
            BaseCommand.send_response(
                self._pending_tcp_socket, self._pending_command_type, self._pending_command_id,
                GripperCommandStatus.kAborted, command_type_struct="H", status_type_struct="H")
        original(self, command_id, tcp_socket)

    stop.answers_interrupted = True
    server_class.stop = stop


@contextmanager
def simulator(render: bool = False) -> Iterator[str]:
    """Run a simulated FR3 with a Franka Hand; yields the address to connect to."""
    try:
        from franky_sim import SimulationServer
        from franky_sim.franka_gripper_server import FrankaGripperServer
        from franky_sim.mujoco_simulator import MujocoSimulator
    except ImportError as e:
        raise RuntimeError(
            "franky-sim could not be imported. Install the 'sim' extra (uv sync --extra sim). "
            "If the error mentions libboost_python38, a ROS environment is leaking into this process: "
            "unset LD_LIBRARY_PATH and PYTHONPATH (see README)."
        ) from e
    _answer_interrupted_gripper_commands(FrankaGripperServer)
    with MujocoSimulator(enable_visualization=render) as sim:
        model = sim.add_robot()
        with SimulationServer(sim) as server:
            server.run_async()
            yield model.hostname
