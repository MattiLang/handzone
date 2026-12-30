"""Embedded franky-sim (MuJoCo FR3) for development, tests and virtual sessions."""

from __future__ import annotations

from collections.abc import Iterator
from contextlib import contextmanager


@contextmanager
def simulator(render: bool = False) -> Iterator[str]:
    """Run a simulated FR3 with a Franka Hand; yields the address to connect to."""
    try:
        from franky_sim import SimulationServer
        from franky_sim.mujoco_simulator import MujocoSimulator
    except ImportError as e:
        raise RuntimeError(
            "franky-sim could not be imported. Install the 'sim' extra (uv sync --extra sim). "
            "If the error mentions libboost_python38, a ROS environment is leaking into this process: "
            "unset LD_LIBRARY_PATH and PYTHONPATH (see README)."
        ) from e
    with MujocoSimulator(enable_visualization=render) as sim:
        model = sim.add_robot()
        with SimulationServer(sim) as server:
            server.run_async()
            yield model.hostname
