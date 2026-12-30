"""Kinematics against poses recorded on the physical FR3 (libfranka O_T_EE)."""

import numpy as np
import pytest

from handzone_franka import fr3


def test_forward_matches_recorded_physical_poses(recorded_poses):
    for name, pose in recorded_poses.items():
        tcp = fr3.forward(np.radians(pose["joint_deg"]))
        # Recorded joints are rounded to 0.001 deg, so allow 0.05 mm.
        assert np.linalg.norm(tcp[:3, 3] * 1000 - pose["xyz_mm"]) < 0.05, name
        assert np.max(np.abs(tcp[:3, :3] - pose["rotation"])) < 1e-3, name


def test_jacobian_matches_finite_differences():
    q = np.array([0.3, -0.5, 0.2, -2.0, 0.4, 1.8, 0.6])
    jac = fr3.jacobian(fr3.forward_frames(q))
    eps = 1e-7
    for i in range(fr3.DOF):
        dq = np.zeros(fr3.DOF)
        dq[i] = eps
        a, b = fr3.forward(q - dq), fr3.forward(q + dq)
        assert np.allclose((b[:3, 3] - a[:3, 3]) / (2 * eps), jac[:3, i], atol=1e-6)
        assert np.allclose(fr3.rotation_error(b[:3, :3], a[:3, :3]) / (2 * eps), jac[3:, i], atol=1e-6)


@pytest.mark.parametrize("perturbation", [0.0, 0.2, 0.5])
def test_inverse_recovers_recorded_poses(recorded_poses, perturbation):
    for name, pose in recorded_poses.items():
        q = np.radians(pose["joint_deg"])
        target = fr3.forward(q)
        result = fr3.inverse(target, q + perturbation)
        assert result.q is not None, name
        reached = fr3.forward(result.q)
        assert np.linalg.norm(reached[:3, 3] - target[:3, 3]) < 1e-5
        assert np.all(result.q >= fr3.Q_MIN) and np.all(result.q <= fr3.Q_MAX)


def test_inverse_prefers_the_seed_configuration(recorded_poses):
    q = np.radians(recorded_poses["Pick_Approach"]["joint_deg"])
    result = fr3.inverse(fr3.forward(q), q)
    assert np.allclose(result.q, q, atol=1e-9)


def test_inverse_with_fixed_elbow_keeps_joint_3():
    q = np.array([0.1, -0.4, 0.0, -2.2, 0.1, 1.9, 0.7])
    result = fr3.inverse(fr3.forward(q), q, elbow=0.3)
    assert result.q is not None
    assert result.q[2] == pytest.approx(0.3)
    assert np.linalg.norm(fr3.forward(result.q)[:3, 3] - fr3.forward(q)[:3, 3]) < 1e-5


def test_inverse_reports_unreachable_pose():
    target = np.eye(4)
    target[:3, 3] = [2.0, 0.0, 0.5]  # beyond the FR3's reach
    result = fr3.inverse(target, np.zeros(7))
    assert result.q is None
    assert result.position_error > 0.5


def test_inverse_success_rate_on_random_reachable_poses():
    rng = np.random.default_rng(42)
    solved = 0
    for _ in range(200):
        q = rng.uniform(fr3.Q_MIN + 0.05, fr3.Q_MAX - 0.05)
        solved += fr3.inverse(fr3.forward(q), q + rng.normal(0, 0.3, 7)).q is not None
    assert solved >= 190


def test_quaternion_round_trip():
    rng = np.random.default_rng(1)
    for _ in range(50):
        quat = rng.normal(size=4)
        quat /= np.linalg.norm(quat)
        back = fr3.matrix_to_quaternion(fr3.quaternion_to_matrix(quat))
        assert np.allclose(back, quat) or np.allclose(back, -quat)
