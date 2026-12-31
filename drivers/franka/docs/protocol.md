# HANDZONe driver protocol (v0.1)

Robot-agnostic protocol between the HANDZONe server and a robot driver.
Transport: one WebSocket connection, JSON text messages. The driver accepts a
single client. The machine-readable definition is `src/handzone_franka/protocol.py`;
`docs/protocol.schema.json` is generated from it
(`uv run python -m handzone_franka.protocol > docs/protocol.schema.json`).

## Conventions

* SI units: metres, radians, seconds. Quaternions are `[x, y, z, w]`.
* All poses are in the robot base frame (`fr3_link0`: x forward, y left, z up,
  right-handed). Unity (left-handed, y up) converts at its boundary.
* `speed` is a fraction (0, 1] of the session's maximum dynamics, which the
  driver configuration fixes (e.g. 50 % of FR3 limits in simulation, 10 % on
  hardware). Clients cannot exceed it.

## Connection

On connect the driver sends a `description`, then `state` messages at about 50 Hz.

```json
{"type": "description", "protocol_version": "0.1", "model": "franka_research_3",
 "session_kind": "simulated", "rehearsal": false, "dof": 7, "joint_names": ["fr3_joint1", "..."],
 "base_frame": "fr3_link0", "tcp_frame": "fr3_hand_tcp",
 "limits": {"q_min": [...], "q_max": [...], "dq_max": [...]},
 "max_dynamics_factor": 0.5, "gripper_max_width": 0.08,
 "capabilities": ["move.joints", "move.joint_path", "move.pose", "move.linear", "move.pose_path",
                  "preview", "jog.joint", "jog.cartesian", "elbow", "recover", "gripper"],
 "epoch": 1}

{"type": "state", "seq": 812, "time": 1764777625.1, "epoch": 1, "mode": "idle",
 "q": [...7], "dq": [...7], "tcp_position": [0.307, 0.0, 0.487],
 "tcp_orientation": [1, 0, 0, 0], "elbow": 0.0,
 "gripper_width": 0.08, "gripper_grasped": false, "active_command": null, "error": null}
```

`mode`: `idle`, `moving`, `jogging`, `error`, `guiding` (hand-guided via the
pilot buttons), `user_stopped` (enabling device released / stop pressed).
While a stopped command is braking, `mode` stays `moving`/`jogging`.

`dq` is the *measured* joint velocity. While the robot's controller tracks a
trajectory it can briefly exceed the commanded value (on the FR3 about 3 % at
10 % dynamics); the commanded velocities themselves stay within
`dq_max` × `max_dynamics_factor` × `speed`.

If the connection closes or stops answering WebSocket pings (about 2 s),
the driver **stops all motion**.

## Epochs

Every command except `stop` and `preview` must carry the current `epoch`
(taken from the latest `state`). The epoch increments on every connection,
`stop`, robot error, runtime-monitor stop and recovery. A command with an
older epoch is rejected with `stale_epoch`. This guarantees that nothing
issued before an interruption runs after it, e.g. a queued VR command after a
teacher pressed stop or after a reconnect.

## Commands

| type | purpose | final statuses |
|---|---|---|
| `move` | go to a target (below) | `succeeded`, `aborted`, `preempted` |
| `preview` | validate + IK without moving | `succeeded` (with `q_goal`, `waypoints`; `pose_q` for a pose path) |
| `jog` | velocity with time-to-live | `succeeded` (`code: expired`), `aborted`, `preempted` |
| `gripper` | `home`, `open`, `move` (width), `grasp` (optional width, force) | `succeeded`, `aborted` |
| `stop` | stop arm and gripper (always accepted); answered once the arm is at rest, a stopped `gripper` command reports its own end | `succeeded` |
| `recover` | clear a robot error (reflex) | `succeeded`, `aborted` |

Each command gets `{"type": "result", "id": ..., "status": "accepted"}` or
`"rejected"`. An accepted command then ends with exactly one final status.
A new `move` or `jog` **preempts** the running one (smoothly, without stopping
in between).

`stop` brings the arm to rest with a jerk-limited stop. The running command
ends `aborted` with code `stopped` and a `message`, and the `stop` result
follows; both are sent **once the arm is at rest**. A runtime-monitor stop
likewise ends its command only when the arm is at rest.

### Move targets

```json
{"type": "move", "id": "m1", "epoch": 3, "speed": 0.5, "target": {"kind": "joints", "q": [7 values]}}
{"type": "move", "id": "m2", "epoch": 3, "target": {"kind": "joint_path", "waypoints": [[7], [7], ...]}}
{"type": "move", "id": "m3", "epoch": 3, "target": {"kind": "pose", "position": [x, y, z],
  "orientation": [x, y, z, w], "elbow": null}}
{"type": "move", "id": "m4", "epoch": 3, "target": {"kind": "linear", "position": [...], "orientation": [...]}}
{"type": "move", "id": "m5", "epoch": 3, "target": {"kind": "pose_path", "poses": [
  {"position": [...], "orientation": [...]},
  {"position": [...], "orientation": [...], "linear": true},
  {"position": [...], "orientation": [...], "elbow": 0.3}]}}
```

* `joints` / `joint_path`: joint-space motion (time-optimal, jerk-limited).
  A path runs as one motion: every waypoint is a target with zero velocity, so
  the arm slows down at each one (in simulation to about 20 % of its peak
  speed) but does not stop and wait. Use this for Grasshopper programs.
* `pose`: the driver solves IK and executes a joint motion. Redundancy: the
  solution nearest the current configuration, or the given `elbow` (joint-3
  angle). The `accepted` result carries `q_goal`, so the client can show it.
* `linear`: straight TCP line keeping the current elbow. The driver solves IK
  every 1 cm / 2° along the line, checks every sample, and executes exactly that
  joint path (the TCP stays within about 1 mm of the line). If the TCP strays
  more than `max_path_deviation` (1 cm by default) the move stops with
  `path_deviation`.
* `pose_path`: up to 50 TCP poses visited in order in one motion, slowing at
  each pose like a joint path. Each pose's IK is seeded with the previous pose's
  configuration (the first with the current one), so neighbouring poses keep a
  similar arm configuration. A pose reaches its target by a joint motion (like
  `pose`, optional `elbow`) or, with `"linear": true`, along a straight TCP line
  from the previous pose at its elbow (like `linear`; `elbow` not allowed).
  Every segment is checked like the corresponding single move; a rejection
  message starts with `Pose N:`. The preview's `pose_q` gives the joint
  configuration at each pose, and `waypoints` always contains them. The
  `path_deviation` monitor does not cover the linear segments of a path.

### Jog (deadman)

```json
{"type": "jog", "id": "j7", "epoch": 3, "mode": "joint", "velocity": [0, 0, 0, 0, 0, 0, 0.3], "ttl_ms": 200}
{"type": "jog", "id": "j8", "epoch": 3, "mode": "cartesian", "velocity": [vx, vy, vz, wx, wy, wz]}
```

Send the same `id` repeatedly (e.g. every 50 ms while a VR button is held).
If refreshes stop, the robot decelerates to rest after `ttl_ms` (capped by
the driver, 500 ms by default). Joints that would leave their operating range
are held still. A robot that is outside its range (e.g. after hand-guiding)
may only be jogged back into it.

A jog id is used for one press only. Once a jog is stopping (after a `stop`,
a runtime-monitor stop or a rejected refresh) or has ended, further refreshes
with its id are **dropped without a result** and never move the arm again,
whatever epoch they carry; the jog keeps its single final result. To jog again,
send a new id.

## Rejection and abort codes

| code | meaning |
|---|---|
| `invalid_request` | malformed message (field and reason in `message`) |
| `stale_epoch` | command from before the last stop/reconnect/error |
| `robot_error` | robot is in an error state; `recover` first |
| `joint_limits` | target or jog outside the operating range |
| `start_outside_joint_limits` | robot itself is outside its range; jog back or hand-guide |
| `workspace` | below the table clearance or outside the allowed TCP box |
| `unreachable` | no IK solution within the operating range |
| `gripper_unavailable`, `gripper_failed`, `busy` | gripper issues (`gripper_failed` includes "no object grasped") |
| `stopped` | ended by a `stop` |
| `client_disconnected` | ended because the client connection was lost |
| `not_allowed` | exceeds the session policy (e.g. gripper force) |
| `recovery_failed` | `recover` did not clear the error |
| `path_deviation` | a linear move left its line by more than the configured tolerance |

Messages in `message` are written for people (students and teachers) and can be
shown in the VR interface directly.

## Responsibilities of the HANDZONe server (not the driver)

* Who may command: one controlling participant per session (lease); everyone
  may `stop`.
* Who may `recover` a physical robot (teacher role).
* Forwarding `stop` when the controlling VR client disconnects.
