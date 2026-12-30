"""The driver stops when the robot's state cannot be read (e.g. FCI ended)."""

import asyncio
import time

import numpy as np
import pytest
from conftest import READY

from handzone_franka.backend import MotionStatus, Snapshot
from handzone_franka.driver import Driver, RobotConnectionLost


class _Backend:
    """Fails the reads whose number (from 1) is in ``failing``, like libfranka's 'Net Exception'."""

    gripper = None
    gripper_max_width = None

    def __init__(self, failing):
        self.failing, self.reads = failing, 0

    def read(self):
        self.reads += 1
        if self.reads in self.failing:
            raise RuntimeError("Net Exception")
        return Snapshot(q=READY.copy(), dq=np.zeros(7), elbow=0.0, robot_mode="idle", has_errors=False, errors=None)

    def poll(self):
        return MotionStatus(running=False)


def test_driver_stops_when_the_robot_is_lost(sim_config):
    driver = Driver(sim_config, _Backend(failing=range(6, 10**6)))
    start = time.monotonic()
    with pytest.raises(RobotConnectionLost, match="Net Exception"):
        asyncio.run(asyncio.wait_for(driver.run_state_loop(), 5))
    assert time.monotonic() - start < 2.0


def test_a_brief_read_failure_is_survived(sim_config):
    driver = Driver(sim_config, _Backend(failing={3, 4, 5}))

    async def run_briefly():
        task = asyncio.create_task(driver.run_state_loop())
        await asyncio.sleep(1.5)
        assert not task.done()
        task.cancel()

    asyncio.run(run_briefly())
