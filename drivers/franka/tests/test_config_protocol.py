import json

import pytest
from conftest import ROOT
from pydantic import ValidationError

from handzone_franka import config, protocol


def test_example_configs_load():
    assert config.load(ROOT / "config/simulation.toml").robot.kind == "simulated"
    physical = config.load(ROOT / "config/physical.example.toml")
    assert physical.robot.kind == "physical" and physical.policy.recovery == "explicit"


def test_physical_robot_cannot_use_automatic_recovery():
    with pytest.raises(ValidationError, match="explicit"):
        config.Config.model_validate({
            "robot": {"kind": "physical", "host": "robot"},
            "policy": {"max_dynamics_factor": 0.1, "max_jog_linear_speed": 0.05,
                       "max_jog_angular_speed": 0.2, "recovery": "automatic"}})


def test_only_simulated_robots_may_run_without_realtime_scheduling():
    assert config.load(ROOT / "config/simulation-docker.toml").robot.realtime == "ignore"
    with pytest.raises(ValidationError, match="realtime"):
        config.Config.model_validate({
            "robot": {"kind": "physical", "host": "robot", "realtime": "ignore"},
            "policy": {"max_dynamics_factor": 0.1, "max_jog_linear_speed": 0.05,
                       "max_jog_angular_speed": 0.2, "recovery": "explicit"}})


def test_unknown_config_keys_are_rejected():
    with pytest.raises(ValidationError):
        config.Config.model_validate({"robot": {"kind": "simulated", "host": "sim", "typo": 1},
                                      "policy": {"max_dynamics_factor": 0.5, "max_jog_linear_speed": 0.2,
                                                 "max_jog_angular_speed": 0.5, "recovery": "automatic"}})


def test_requests_parse_into_typed_messages():
    move = protocol.request_adapter.validate_json(json.dumps(
        {"type": "move", "id": "a", "epoch": 3,
         "target": {"kind": "pose", "position": [0.5, 0, 0.4], "orientation": [1, 0, 0, 0]}}))
    assert isinstance(move, protocol.Move) and isinstance(move.target, protocol.PoseTarget)
    assert move.speed == 0.5
    stop = protocol.request_adapter.validate_json('{"type": "stop"}')
    assert isinstance(stop, protocol.Stop)


@pytest.mark.parametrize("payload", [
    {"type": "move", "id": "a", "epoch": 1, "target": {"kind": "joints", "q": [0] * 6}},
    {"type": "move", "id": "a", "epoch": 1, "target": {"kind": "joints", "q": [0] * 7}, "speed": 2},
    {"type": "move", "id": "a", "epoch": 1, "target": {"kind": "joints", "q": [0] * 7}, "extra": 1},
    {"type": "jog", "id": "j", "epoch": 1, "mode": "joint", "velocity": [0] * 7, "ttl_ms": 5},
    {"type": "explode"},
])
def test_malformed_requests_are_rejected(payload):
    with pytest.raises(ValidationError):
        protocol.request_adapter.validate_json(json.dumps(payload))


def test_json_schema_export():
    schema = protocol.json_schema()
    assert "request" in schema and "event" in schema
    json.dumps(schema)


def _rehearsal(**robot):
    return {"robot": {"kind": "simulated", "host": "sim", "rehearsal": True, **robot},
            "policy": {"max_dynamics_factor": 0.1, "max_jog_linear_speed": 0.05,
                       "max_jog_angular_speed": 0.2, "recovery": "explicit"}}


def test_rehearsal_stays_a_simulated_session():
    cfg = config.Config.model_validate(_rehearsal())
    assert cfg.robot.kind == "simulated" and cfg.robot.rehearsal
    assert not config.load(ROOT / "config/simulation.toml").robot.rehearsal


@pytest.mark.parametrize("payload", [
    _rehearsal(kind="physical", host="robot"),  # never on the real robot
    _rehearsal(host="192.168.3.222"),           # only with the embedded simulator
    {**_rehearsal(), "policy": {**_rehearsal()["policy"], "recovery": "automatic"}},
])
def test_rehearsal_is_refused_outside_the_simulator(payload):
    with pytest.raises(ValidationError):
        config.Config.model_validate(payload)
