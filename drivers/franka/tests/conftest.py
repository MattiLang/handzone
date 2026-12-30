import json
from pathlib import Path

import numpy as np
import pytest

from handzone_franka import config

ROOT = Path(__file__).resolve().parents[1]
READY = np.array([0.0, -np.pi / 4, 0.0, -3 * np.pi / 4, 0.0, np.pi / 2, np.pi / 4])


@pytest.fixture(scope="session")
def recorded_poses() -> dict:
    return json.loads((ROOT / "tests/fixtures/recorded_poses.json").read_text())["poses"]


@pytest.fixture(scope="session")
def sim_config() -> config.Config:
    return config.load(ROOT / "config/simulation.toml")
