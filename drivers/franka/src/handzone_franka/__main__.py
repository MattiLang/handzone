"""Command-line entry point: ``handzone-franka --config config/simulation.toml``."""

from __future__ import annotations

import argparse
import asyncio
import contextlib
import logging
import sys

import numpy as np

from . import config as config_module
from . import fr3
from .backend import FrankyBackend
from .driver import Driver, RobotConnectionLost
from .server import run
from .sim import simulator

log = logging.getLogger("handzone_franka")


def check_end_effector(backend: FrankyBackend, cfg: config_module.Config) -> str | None:
    """Compare the robot's configured flange-to-TCP transform with ours.

    On the real robot F_T_EE comes from the end-effector configuration in Desk;
    if it differs from the driver's model, every Cartesian value would be wrong.
    """
    robot, ours = backend.flange_to_tcp(), cfg.end_effector.matrix()
    dp = np.linalg.norm(robot[:3, 3] - ours[:3, 3])
    dr = np.linalg.norm(fr3.rotation_error(robot[:3, :3], ours[:3, :3]))
    if dp > 1e-3 or dr > np.radians(0.5):
        return (f"robot F_T_EE differs from end_effector config by {dp * 1000:.1f} mm / "
                f"{np.degrees(dr):.1f} deg")
    return None


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="HANDZONe Franka Research 3 driver")
    parser.add_argument("--config", required=True)
    parser.add_argument("--render", action="store_true", help="show the MuJoCo viewer (simulation only)")
    parser.add_argument("--log-level", default="INFO")
    args = parser.parse_args(argv)
    logging.basicConfig(level=args.log_level, format="%(asctime)s %(levelname)s %(name)s: %(message)s")

    cfg = config_module.load(args.config)
    log.info("Starting %s FR3 driver (max dynamics factor %.2f, recovery %s)",
             cfg.robot.kind, cfg.policy.max_dynamics_factor, cfg.policy.recovery)
    if cfg.robot.rehearsal:
        log.warning("REHEARSAL: simulated robot; clients are asked to treat it as a physical session")

    with contextlib.ExitStack() as stack:
        host = stack.enter_context(simulator(args.render)) if cfg.robot.host == "sim" else cfg.robot.host
        backend = FrankyBackend(host, max_dynamics_factor=cfg.policy.max_dynamics_factor,
                                torque_threshold=cfg.collision.torque_threshold,
                                force_threshold=cfg.collision.force_threshold, gripper=cfg.robot.gripper,
                                realtime=cfg.robot.realtime == "enforce")
        mismatch = check_end_effector(backend, cfg)
        if mismatch and cfg.robot.kind == "physical":
            log.error("Refusing to start: %s. Fix the Desk end-effector or [end_effector] config.", mismatch)
            return 1
        if mismatch:
            log.warning("End-effector mismatch: %s", mismatch)
        try:
            asyncio.run(run(Driver(cfg, backend), cfg.server.host, cfg.server.port))
        except KeyboardInterrupt:
            log.info("Shutting down")
        except RobotConnectionLost as e:
            log.critical("Lost the robot (%s). Driver stopped; check Desk (errors, FCI), then restart it.", e)
            return 2
    return 0


if __name__ == "__main__":
    sys.exit(main())
