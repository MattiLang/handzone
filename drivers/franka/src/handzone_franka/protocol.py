"""HANDZONe robot driver protocol: JSON messages over a WebSocket.

Conventions: SI units, radians, quaternions as (x, y, z, w), all poses in the
robot base frame (x forward, y left, z up). Clients convert to their own frames.

Run ``python -m handzone_franka.protocol`` to print the JSON Schema of all
messages (input for HANDZONe's schema/code generation).

Lifecycle of a command (``move``, ``jog``, ``gripper``, ``recover``):
``accepted`` | ``rejected``, then for accepted commands exactly one of
``succeeded`` | ``aborted`` | ``preempted``. ``preview`` answers with a single
``succeeded`` or ``rejected``.

Every command except ``stop`` and ``preview`` carries the ``epoch`` it was
issued in. The driver increments the epoch on every connection, stop, error
and recovery, and rejects commands from older epochs. This prevents commands
queued before an interruption from executing after it.
"""

from __future__ import annotations

import json
from typing import Annotated, Literal

from pydantic import BaseModel, ConfigDict, Field, TypeAdapter, model_validator

PROTOCOL_VERSION = "0.1"

Vec3 = Annotated[list[float], Field(min_length=3, max_length=3)]
Vec6 = Annotated[list[float], Field(min_length=6, max_length=6)]
Vec7 = Annotated[list[float], Field(min_length=7, max_length=7)]
Quaternion = Annotated[list[float], Field(min_length=4, max_length=4, description="x, y, z, w")]
CommandId = Annotated[str, Field(min_length=1, max_length=64)]


class _Message(BaseModel):
    model_config = ConfigDict(extra="forbid")


# --- Targets ---------------------------------------------------------------

class JointsTarget(_Message):
    kind: Literal["joints"]
    q: Vec7


class JointPathTarget(_Message):
    """Joint-space waypoints in one motion (e.g. a Grasshopper program); it slows down at each waypoint."""

    kind: Literal["joint_path"]
    waypoints: Annotated[list[Vec7], Field(min_length=1, max_length=500)]


class PoseTarget(_Message):
    """TCP pose reached by a joint-space motion; IK chooses the joint configuration."""

    kind: Literal["pose"]
    position: Vec3
    orientation: Quaternion
    elbow: float | None = Field(None, description="Joint 3 position [rad]; omitted = nearest to current.")


class LinearTarget(_Message):
    """TCP pose reached along a straight Cartesian line, keeping the current elbow."""

    kind: Literal["linear"]
    position: Vec3
    orientation: Quaternion


class PathPose(_Message):
    position: Vec3
    orientation: Quaternion
    elbow: float | None = Field(None, description="Joint 3 position [rad]; omitted = nearest to the previous pose.")
    linear: bool = Field(False, description="Reach this pose along a straight TCP line from the previous one, "
                                            "keeping the previous elbow (elbow must then be omitted).")

    @model_validator(mode="after")
    def _linear_keeps_the_elbow(self):
        if self.linear and self.elbow is not None:
            raise ValueError("a linear pose keeps the previous elbow: omit elbow")
        return self


class PosePathTarget(_Message):
    """TCP poses visited in order in one motion; it slows down at each pose.

    Each pose's joint configuration is solved from the previous pose's (the first from
    the current one), so consecutive poses keep similar arm configurations.
    """

    kind: Literal["pose_path"]
    poses: Annotated[list[PathPose], Field(min_length=1, max_length=50)]


Target = Annotated[JointsTarget | JointPathTarget | PoseTarget | LinearTarget | PosePathTarget,
                   Field(discriminator="kind")]


# --- Requests (client -> driver) ------------------------------------------

class Move(_Message):
    type: Literal["move"]
    id: CommandId
    epoch: int
    target: Target
    speed: float = Field(0.5, gt=0, le=1, description="Fraction of the session's maximum dynamics.")


class Preview(_Message):
    type: Literal["preview"]
    id: CommandId
    target: Target


class Jog(_Message):
    """Velocity command that expires after ttl_ms unless refreshed with the same id (deadman)."""

    type: Literal["jog"]
    id: CommandId
    epoch: int
    mode: Literal["joint", "cartesian"]
    velocity: Annotated[list[float], Field(min_length=6, max_length=7,
                                           description="joint: 7 rad/s; cartesian: vx vy vz wx wy wz")]
    ttl_ms: int = Field(200, ge=20)


class Gripper(_Message):
    type: Literal["gripper"]
    id: CommandId
    epoch: int
    action: Literal["move", "grasp", "open", "home"]
    width: float | None = Field(None, ge=0, description="[m] for move and grasp")
    force: float | None = Field(None, gt=0, description="[N] for grasp")
    speed: float = Field(0.05, gt=0, le=0.1, description="[m/s]")


class Stop(_Message):
    """Always accepted. Stops arm and gripper motion and increments the epoch."""

    type: Literal["stop"]
    id: CommandId | None = None


class Recover(_Message):
    type: Literal["recover"]
    id: CommandId
    epoch: int


Request = Annotated[Move | Preview | Jog | Gripper | Stop | Recover, Field(discriminator="type")]
request_adapter: TypeAdapter[Request] = TypeAdapter(Request)


# --- Events (driver -> client) --------------------------------------------

class JointLimits(_Message):
    q_min: Vec7
    q_max: Vec7
    dq_max: Vec7


class Description(_Message):
    type: Literal["description"] = "description"
    protocol_version: str = PROTOCOL_VERSION
    model: Literal["franka_research_3"] = "franka_research_3"
    session_kind: Literal["simulated", "physical"]
    rehearsal: bool = Field(False, description="Simulated, but run under the physical session's settings: "
                                               "clients should treat it as a physical session.")
    dof: int = 7
    joint_names: list[str]
    base_frame: str = "fr3_link0"
    tcp_frame: str = "fr3_hand_tcp"
    limits: JointLimits
    max_dynamics_factor: float
    gripper_max_width: float | None
    capabilities: list[str]
    epoch: int


class State(_Message):
    type: Literal["state"] = "state"
    seq: int
    time: float
    epoch: int
    mode: Literal["idle", "moving", "jogging", "error", "guiding", "user_stopped", "disconnected"]
    q: Vec7
    dq: Vec7
    tcp_position: Vec3
    tcp_orientation: Quaternion
    elbow: float
    gripper_width: float | None
    gripper_grasped: bool | None
    active_command: str | None
    error: str | None


ResultStatus = Literal["accepted", "rejected", "succeeded", "aborted", "preempted"]

ReasonCode = Literal[
    "invalid_request", "stale_epoch", "robot_error", "joint_limits", "start_outside_joint_limits",
    "workspace", "unreachable", "gripper_unavailable", "gripper_failed", "busy", "stopped",
    "client_disconnected", "expired", "recovery_failed", "not_allowed", "path_deviation",
]


class Result(_Message):
    type: Literal["result"] = "result"
    id: str | None
    status: ResultStatus
    code: ReasonCode | None = None
    message: str | None = None
    q_goal: Vec7 | None = Field(None, description="Final joint configuration (move/preview).")
    waypoints: list[Vec7] | None = Field(None, description="Joint waypoints for preview display.")
    pose_q: list[Vec7] | None = Field(None, description="pose_path preview: joint configuration at each pose.")
    final_error: float | None = Field(None, description="Max joint error at completion [rad].")


Event = Annotated[Description | State | Result, Field(discriminator="type")]


def json_schema() -> dict:
    return {
        "request": TypeAdapter(Request).json_schema(),
        "event": TypeAdapter(Event).json_schema(),
    }


if __name__ == "__main__":
    print(json.dumps(json_schema(), indent=2))
