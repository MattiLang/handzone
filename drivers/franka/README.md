# HANDZONe Franka Research 3 driver

A small service that connects a Franka Research 3 (physical or simulated) to
the [HANDZONe](https://github.com/newmedia-centre/handzone) VR robotics
laboratory. It speaks the robot-agnostic **HANDZONe driver protocol** (JSON
over WebSocket) to the HANDZONe server, and uses
[franky](https://github.com/TimSchneider42/franky) to control the robot.

```
HANDZONe server ──WebSocket/JSON──▶ handzone-franka ──franky──▶ libfranka ──FCI──▶ FR3
                                        (this package)     1 kHz real-time loop
```

The HANDZONe server, Unity and Grasshopper never take part in real-time
control. They send *targets* (joint or Cartesian goals, jog velocities, gripper
actions). franky generates jerk-limited trajectories online (Ruckig) in its own
1 kHz real-time thread.

> **Safety.** This software is a plausibility and usability layer. It is
> **not** a safety function. Franka's safety functions, the enabling device
> and the emergency stop are the protective measures. Physical operation
> requires a commissioned configuration and lab approval.

## What it does

| Feature | Notes |
|---|---|
| State stream | Joints, TCP pose, elbow, gripper, mode, about 50 Hz |
| `move` | To joints, a joint path (e.g. a Grasshopper program), a TCP pose (IK chooses joints, nearest to current), or along a straight TCP line |
| `preview` | Same validation and IK as `move`, without moving: returns goal and waypoints for display |
| `jog` | Joint or Cartesian velocity with a time-to-live: the robot stops unless refreshed (deadman) |
| `gripper` | home, open, move, grasp |
| `stop` | Always accepted; controlled stop of arm and gripper |
| `recover` | Explicit error recovery (automatic recovery only in simulation) |

Validation (in `validation.py`) enforces Franka's rectangular joint limits
with a margin, a table plane and a TCP workspace box, before execution and
at runtime. A robot that starts outside these limits (e.g. after hand-guiding)
can be jogged back in but not further out. See `docs/protocol.md` for the
message reference.

## Quick start (simulation, no robot needed)

Requirements: Linux x86_64, [uv](https://docs.astral.sh/uv/).

```bash
uv sync --extra sim                                   # Python 3.12 venv, franky, franky-sim
uv run handzone-franka --config config/simulation.toml          # add --render for a viewer
```

The driver then listens on `ws://127.0.0.1:8765`. Run the tests with:

```bash
uv run pytest                 # unit + simulation integration tests
uv run pytest -m "not sim"    # fast unit tests only
```

To watch the driver at work, start it with `--render` and run the guided demo in
a second terminal. It acts as a HANDZONe client: joint and straight-line moves
with the poses recorded on the real FR3, a joint path, deadman jogging,
rejected commands and a stop halfway through a motion. Add `--step` to pause
before each part.

```bash
uv run python examples/demo.py
```

> **Workstations with ROS 1 sourced in `~/.bashrc`:** ROS sets
> `LD_LIBRARY_PATH`/`PYTHONPATH`, which makes franky-sim's Pinocchio load
> ROS's Boost and crash (`libboost_python38 … undefined symbol`). Run with
> `env -u LD_LIBRARY_PATH -u PYTHONPATH uv run …` or from a shell without ROS.

## Simulated FR3 in a container (virtual sessions)

The HANDZONe server starts one simulated FR3 per virtual session, like its URSim
containers. The image runs this driver with the embedded simulator:

```bash
docker build -t handzone-franka-sim:dev .
docker run --rm -p 8765:8765 handzone-franka-sim:dev
```

It uses `config/simulation-docker.toml`: it listens on all interfaces of the
container, and runs without realtime scheduling (`robot.realtime = "ignore"`, which
the configuration allows for simulated robots only).

## Physical robot

1. The FR3 must run system software that uses robot server protocol 10
   (system version 5.9 or later). Other versions need a different franky wheel
   index in `pyproject.toml`.
2. The workstation needs a PREEMPT_RT kernel and real-time permissions
   (`rtprio`, `memlock`), as for any libfranka application.
3. Copy `config/physical.example.toml` to `config/local/physical.toml`
   (git-ignored) and fill in the robot address, the measured workspace and the
   end-effector. The driver refuses to start if the end-effector configured in
   Desk differs from `[end_effector]`.
4. Note that connecting **is not read-only**: the driver sets collision
   thresholds (`[collision]`) on startup and logs them.
5. If the robot's state cannot be read for 1 s (FCI deactivated, controller
   restarted, cable), the driver logs a CRITICAL message and exits with code 2.
   Check Desk, then start it again.

### Rehearsal

To try a physical session without the robot, copy the physical config to
`config/local/rehearsal.toml` and change `[robot]` to `kind = "simulated"`,
`host = "sim"`, `rehearsal = true` (and give it its own `[server] port`). The
embedded simulator then runs under the physical policy, workspace and table.
The description keeps `session_kind: "simulated"` (so the HANDZONe server's
development login keeps working) and adds `rehearsal: true`, which clients
treat like a physical session. The driver logs a REHEARSAL warning, and
refuses `rehearsal` with a real robot or with automatic recovery.

## Layout

```
src/handzone_franka/
  fr3.py         FR3 limits (with sources), forward/inverse kinematics
  config.py      TOML configuration and its safeguards
  validation.py  limit/workspace checks, jog limiting, runtime monitor
  backend.py     the only module that uses franky
  driver.py      command lifecycle, epochs, state loop
  protocol.py    message definitions (pydantic); JSON Schema export
  server.py      WebSocket transport (one client)
  sim.py         embedded franky-sim
tests/           unit tests and simulation integration tests
config/          simulation config and the physical template
```

## Licence

MIT. Kinematic parameters and limits are taken from Franka's published
specifications (see `fr3.py`).
