"""Driver configuration, loaded from a TOML file.

Lab-specific files (robot address, measured workspace, tool) are not committed:
copy ``config/physical.example.toml`` to ``config/local/`` and edit it there.
"""

from __future__ import annotations

import tomllib
from pathlib import Path
from typing import Literal

import numpy as np
from pydantic import BaseModel, ConfigDict, Field, model_validator

from . import fr3


class _Section(BaseModel):
    model_config = ConfigDict(extra="forbid", frozen=True)


class RobotConfig(_Section):
    kind: Literal["simulated", "physical"]
    host: str = Field(description='Robot (FCI) address, or "sim" to start an embedded franky-sim.')
    gripper: bool = True
    rehearsal: bool = Field(False, description="Simulation only: the description says rehearsal, so clients "
                                                "can rehearse a physical session without the robot.")
    realtime: Literal["enforce", "ignore"] = Field("enforce", description="Simulation only: 'ignore' runs "
                                                   "without realtime scheduling (e.g. in a container).")


class ServerConfig(_Section):
    host: str = "127.0.0.1"
    port: int = 8765
    state_rate_hz: float = Field(50.0, gt=0, le=200)


class PolicyConfig(_Section):
    max_dynamics_factor: float = Field(
        gt=0, le=1, description="Upper bound on the fraction of FR3 velocity/acceleration/jerk limits.")
    position_margin: float = Field(0.02, ge=0, description="Margin [rad] inside the rectangular joint limits.")
    max_jog_ttl_ms: int = Field(500, ge=50, le=2000)
    max_jog_linear_speed: float = Field(gt=0, description="[m/s]")
    max_jog_angular_speed: float = Field(gt=0, description="[rad/s]")
    max_path_deviation: float = Field(
        0.01, gt=0, le=0.05, description="[m] a linear move stops if the TCP strays further from its line.")
    max_gripper_force: float = Field(40.0, gt=0, le=70)
    recovery: Literal["explicit", "automatic"] = Field(
        description='"explicit": only a recover command clears errors. "automatic": simulation only.')


class WorkspaceConfig(_Section):
    table_height: float = Field(0.0, description="Table surface z [m] in the robot base frame.")
    tcp_clearance: float = 0.005
    flange_clearance: float = 0.05
    link_clearance: float = 0.10
    hand_clearance: float = Field(0.01, ge=0, description=(
        "Clearance [m] above the table for every point of the Franka Hand model (housing and fingertips, "
        "fingers taken fully open), in addition to the TCP, flange and link points."))
    box_min: tuple[float, float, float] = (-0.3, -0.85, 0.0)
    box_max: tuple[float, float, float] = (0.9, 0.85, 1.2)


class CollisionConfig(_Section):
    torque_threshold: float = Field(20.0, gt=0, description="[Nm], applied to all joints at startup.")
    force_threshold: float = Field(30.0, gt=0, description="[N], applied to all Cartesian axes at startup.")


class EndEffectorConfig(_Section):
    """Flange-to-TCP transform. Must match the end-effector configured in Desk."""

    translation: tuple[float, float, float] = (0.0, 0.0, 0.1034)
    rotation_z_deg: float = -45.0
    franka_hand: bool = Field(True, description="A Franka Hand is mounted: check its housing and fingertips "
                                                "against the table.")

    def matrix(self) -> np.ndarray:
        theta = np.radians(self.rotation_z_deg)
        t = np.eye(4)
        t[:2, :2] = [[np.cos(theta), -np.sin(theta)], [np.sin(theta), np.cos(theta)]]
        t[:3, 3] = self.translation
        return t


class Config(_Section):
    robot: RobotConfig
    server: ServerConfig = ServerConfig()
    policy: PolicyConfig
    workspace: WorkspaceConfig = WorkspaceConfig()
    collision: CollisionConfig = CollisionConfig()
    end_effector: EndEffectorConfig = EndEffectorConfig()

    @model_validator(mode="after")
    def _physical_safeguards(self) -> Config:
        if self.robot.kind == "physical":
            if self.policy.recovery != "explicit":
                raise ValueError("physical robots require policy.recovery = \"explicit\"")
            if self.robot.host == "sim":
                raise ValueError('robot.kind = "physical" cannot use host = "sim"')
            if self.robot.rehearsal:
                raise ValueError('robot.rehearsal is for simulated robots only')
            if self.robot.realtime != "enforce":
                raise ValueError('physical robots require robot.realtime = "enforce"')
        if self.robot.rehearsal:
            if self.robot.host != "sim":
                raise ValueError('robot.rehearsal needs the embedded simulator (host = "sim")')
            if self.policy.recovery != "explicit":
                raise ValueError('a rehearsal behaves like a physical session: policy.recovery = "explicit"')
        return self


    @property
    def q_min(self) -> np.ndarray:
        return fr3.Q_MIN + self.policy.position_margin

    @property
    def q_max(self) -> np.ndarray:
        return fr3.Q_MAX - self.policy.position_margin


def load(path: str | Path) -> Config:
    with open(path, "rb") as f:
        return Config.model_validate(tomllib.load(f))
