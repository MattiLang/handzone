import numpy as np
import pytest
from conftest import READY

from handzone_franka import fr3
from handzone_franka.validation import Rejected, Validator


@pytest.fixture
def v(sim_config):
    return Validator(sim_config)


def test_recorded_physical_poses_are_valid_targets(v, recorded_poses):
    for name, pose in recorded_poses.items():
        plan = v.plan_joints(READY, [np.radians(pose["joint_deg"])], "joints")
        assert np.allclose(plan.q_goal, np.radians(pose["joint_deg"])), name


def test_target_outside_rectangular_limits_is_rejected(v):
    goal = READY.copy()
    goal[3] = -2.95  # inside the full mechanical range, outside the rectangular one
    with pytest.raises(Rejected) as e:
        v.plan_joints(READY, [goal], "joints")
    assert e.value.code == "joint_limits" and "joint 4" in e.value.message


def test_margin_is_applied_inside_rectangular_limits(v, sim_config):
    goal = READY.copy()
    goal[0] = fr3.Q_MAX[0] - sim_config.policy.position_margin / 2
    with pytest.raises(Rejected):
        v.plan_joints(READY, [goal], "joints")


def test_start_outside_limits_is_reported_clearly(v):
    start = READY.copy()
    start[3] = -2.840222  # the situation observed on the physical robot
    with pytest.raises(Rejected) as e:
        v.plan_joints(start, [READY], "joints")
    assert e.value.code == "start_outside_joint_limits"
    assert "joint 4 below range" in e.value.message


def test_motion_through_the_table_is_rejected(v):
    goal = READY.copy()
    goal[1] = 1.5  # shoulder forward and down: hand ends below the table
    with pytest.raises(Rejected) as e:
        v.plan_joints(READY, [goal], "joints")
    assert e.value.code == "workspace"


def test_joint_path_checks_every_segment(v, recorded_poses):
    path = [np.radians(p["joint_deg"]) for p in recorded_poses.values()]
    assert len(v.plan_joints(READY, path, "joint_path").waypoints) == len(path)
    bad = READY.copy()
    bad[1] = 1.5
    with pytest.raises(Rejected):
        v.plan_joints(READY, path[:2] + [bad] + path[2:], "joint_path")


def test_linear_plan_keeps_elbow_and_follows_the_line(v):
    start_tcp = fr3.forward(READY, v.tcp)
    goal = start_tcp.copy()
    goal[:3, 3] += [0.1, 0.1, -0.15]
    plan = v.plan_linear(READY, goal)
    assert all(q[2] == pytest.approx(READY[2]) for q in plan.waypoints)
    for q in plan.waypoints:
        p = fr3.forward(q, v.tcp)[:3, 3]
        # distance from the straight line start -> goal
        d = goal[:3, 3] - start_tcp[:3, 3]
        r = p - start_tcp[:3, 3]
        assert np.linalg.norm(r - d * (r @ d) / (d @ d)) < 1e-4
    assert np.linalg.norm(fr3.forward(plan.q_goal, v.tcp)[:3, 3] - goal[:3, 3]) < 1e-5


def test_line_deviation_is_distance_to_the_segment(v):
    start = fr3.forward(READY, v.tcp)[:3, 3]
    line = (start, start + [0.0, 0.0, -0.1])
    assert v.line_deviation(READY, line) == pytest.approx(0.0, abs=1e-9)
    assert v.line_deviation(READY, (start + [0.03, 0.0, 0.0], start + [0.03, 0.0, -0.1])) == pytest.approx(0.03)
    # beyond the end of the segment the distance is to the end point
    assert v.line_deviation(READY, (start + [0.0, 0.0, -0.04], start + [0.0, 0.0, -0.1])) == pytest.approx(0.04)


def test_linear_plan_into_the_table_is_rejected(v):
    goal = fr3.forward(READY, v.tcp)
    goal[2, 3] = -0.05
    with pytest.raises(Rejected) as e:
        v.plan_linear(READY, goal)
    assert e.value.code in ("workspace", "unreachable")


def test_target_below_the_table_or_outside_the_box_is_a_workspace_rejection(v):
    goal = fr3.forward(READY, v.tcp)
    goal[2, 3] = -0.05
    with pytest.raises(Rejected) as e:
        v.plan_linear(READY, goal)
    assert e.value.code == "workspace" and "below the table" in e.value.message
    goal[2, 3], goal[0, 3] = 0.3, 1.5
    with pytest.raises(Rejected) as e:
        v.solve_pose(goal, READY, None)
    assert e.value.code == "workspace" and "x above" in e.value.message


def test_unreachable_pose_is_rejected(v):
    with pytest.raises(Rejected) as e:
        v.solve_pose(fr3.pose_matrix([0.85, 0.8, 1.1], [1, 0, 0, 0]), READY, None)  # inside the box, beyond reach
    assert e.value.code == "unreachable"


def test_joint_jog_is_clamped_to_the_dynamics_factor(v):
    dq = v.limit_joint_jog(READY, np.full(7, 10.0), horizon=0.2)
    assert np.allclose(dq, fr3.DQ_PLAN * v.factor)


def test_joint_jog_stops_short_of_the_limit_but_may_leave_it(v):
    near = READY.copy()
    near[0] = v.q_max[0] - 0.01
    out = v.limit_joint_jog(near, np.array([0.5, 0, 0, 0, 0, 0, 0.1]), horizon=0.2)
    assert out[0] == 0.0 and out[6] == pytest.approx(0.1)
    back = v.limit_joint_jog(near, np.array([-0.5, 0, 0, 0, 0, 0, 0]), horizon=0.2)
    assert back[0] == pytest.approx(-0.5)


def test_robot_outside_its_range_can_be_jogged_back_in_only(v):
    start = READY.copy()
    start[3] = -2.840222
    assert v.limit_joint_jog(start, np.array([0, 0, 0, 0.2, 0, 0, 0]), 0.2)[3] == pytest.approx(0.2)
    assert v.limit_joint_jog(start, np.array([0, 0, 0, -0.2, 0, 0, 0]), 0.2)[3] == 0.0


def test_cartesian_jog_speed_is_capped(v, sim_config):
    twist = v.limit_cartesian_jog(READY, np.array([0, 1.0, 0, 0, 0, 0]), 0.2)
    assert np.linalg.norm(twist[:3]) == pytest.approx(sim_config.policy.max_jog_linear_speed)


def test_cartesian_jog_is_scaled_not_rejected_when_a_joint_is_too_fast(v):
    twist = v.limit_cartesian_jog(READY, np.array([1.0, 0, 0, 0, 0, 0]), 0.2)
    assert twist[0] > 0 and np.allclose(twist[1:], 0, atol=1e-12)
    dq = v.joint_velocity_for_twist(READY, twist)
    assert np.all(np.abs(dq) <= fr3.DQ_PLAN * v.factor + 1e-9)


def test_cartesian_jog_towards_the_table_is_rejected_near_it(v, recorded_poses):
    q = np.radians(recorded_poses["grasp-cube"]["joint_deg"])  # TCP 16 mm above the table
    with pytest.raises(Rejected):
        v.limit_cartesian_jog(q, np.array([0, 0, -0.25, 0, 0, 0]), 0.2)
    v.limit_cartesian_jog(q, np.array([0, 0, 0.25, 0, 0, 0]), 0.2)  # moving up is fine


def _tilted_near_table(v, recorded_poses, tilt_deg: float) -> np.ndarray:
    """Joint goal with the TCP 40 mm above base z 0 and the hand rolled about the tool x axis."""
    q = np.radians(recorded_poses["grasp-cube"]["joint_deg"])
    pose = fr3.forward_frames(q, v.tcp)[-1].copy()
    pose[2, 3] = 0.04
    t = np.radians(tilt_deg)
    pose[:3, :3] = pose[:3, :3] @ np.array([[1, 0, 0], [0, np.cos(t), -np.sin(t)], [0, np.sin(t), np.cos(t)]])
    return v.solve_pose(pose, q, None)


def test_tilted_open_gripper_near_the_table_is_rejected(v, recorded_poses):
    # 16 Dec: the fingertips reached the table while the TCP was above its clearance.
    v.plan_joints(READY, [_tilted_near_table(v, recorded_poses, 0)], "joints")
    with pytest.raises(Rejected) as e:
        v.plan_joints(READY, [_tilted_near_table(v, recorded_poses, 50)], "joints")
    assert e.value.code == "workspace" and ("fingertips" in e.value.message or "housing" in e.value.message)


def test_gripper_check_can_be_switched_off(sim_config, recorded_poses):
    no_hand = sim_config.model_copy(update={
        "end_effector": sim_config.end_effector.model_copy(update={"franka_hand": False})})
    v = Validator(no_hand)
    v.plan_joints(READY, [_tilted_near_table(v, recorded_poses, 50)], "joints")


def test_fingertips_are_checked_below_the_tcp(v, recorded_poses):
    # Hand pointing down: the fingertips end about 11.6 mm (with margin) below the TCP.
    q = np.radians(recorded_poses["Place"]["joint_deg"])
    frames = fr3.forward_frames(q, v.tcp)
    fingertips = v._hand_margins(frames[fr3.DOF])[1] + v._hand_floor
    assert 0.010 < frames[-1][2, 3] - fingertips < 0.013


def test_joint_jog_is_checked_along_its_predicted_path(v, monkeypatch):
    calls = []

    def violation_halfway(q, reference):
        calls.append(q)
        return "fingertips above table violated by 1 mm" if len(calls) == 2 else None

    monkeypatch.setattr(v, "_workspace_violation", violation_halfway)
    with pytest.raises(Rejected) as e:
        v.limit_joint_jog(READY, np.array([0.1, 0, 0, 0, 0, 0, 0]), 0.2)
    assert e.value.code == "workspace" and "fingertips" in e.value.message


def test_runtime_monitor_flags_only_worsening_violations(v):
    outside = READY.copy()
    outside[3] = v.q_min[3] - 0.01
    assert "joint 4" in v.monitor(outside, np.array([0, 0, 0, -0.2, 0, 0, 0]))
    assert v.monitor(outside, np.array([0, 0, 0, 0.2, 0, 0, 0])) is None
    assert v.monitor(READY, np.full(7, 0.1)) is None


def test_goals_keep_a_slack_inside_the_operating_range(v):
    # A goal on the edge the runtime monitor enforces would trip it when the arm settles.
    edge = READY.copy()
    edge[4] = v.q_min[4]
    with pytest.raises(Rejected) as e:
        v.plan_joints(READY, [edge], "joints")
    assert e.value.code == "joint_limits"
    edge[4] = v.plan_q_min[4]
    v.plan_joints(READY, [edge], "joints")


def test_ik_goals_stay_inside_the_planning_range(v):
    # Start with joint 5 parked on its edge, as left by the move that tripped the monitor.
    start = np.array([-0.545, 1.030, 0.777, -0.899, 2.488, 1.484, -1.997])
    pose = fr3.pose_matrix([0.804, -0.032, 0.599], [0.119, 0.500, 0.069, 0.855])
    q = v.solve_pose(pose, start, None)
    assert np.all(q >= v.plan_q_min - 1e-9) and np.all(q <= v.plan_q_max + 1e-9)


def test_robot_just_outside_its_range_can_be_moved_back_in(v):
    start = READY.copy()
    start[4] = v.q_min[4] - 0.005  # settled just past the edge
    assert np.allclose(v.plan_joints(start, [READY], "joints").q_goal, READY)
    v.solve_pose(fr3.forward(READY, v.tcp), start, None)
    with pytest.raises(Rejected) as e:  # a straight line keeps the start's elbow: no recovery
        v.plan_linear(start, fr3.forward(READY, v.tcp))
    assert e.value.code == "start_outside_joint_limits"


def _square(v):
    """A 10 cm square in a horizontal plane in front of READY, back to the start pose."""
    tcp = fr3.forward(READY, v.tcp)
    corners = [[0.1, 0, 0], [0.1, 0.1, 0], [0, 0.1, 0], [0, 0, 0]]
    poses = []
    for c in corners:
        pose = tcp.copy()
        pose[:3, 3] += c
        poses.append(pose)
    return poses


def test_pose_path_chains_ik_from_pose_to_pose(v):
    poses = _square(v)
    plan = v.plan_pose_path(READY, [(p, None, False) for p in poses])
    assert plan.kind == "pose_path" and plan.keys == [0, 1, 2, 3]
    for key, pose in zip(plan.keys, poses, strict=True):
        assert np.allclose(fr3.forward(plan.waypoints[key], v.tcp), pose, atol=1e-4)
    # Back at the start pose, solved from its neighbour: the arm returns to its start configuration.
    assert np.max(np.abs(plan.q_goal - READY)) < 0.05


def test_pose_path_linear_segments_stay_on_their_lines(v):
    poses = _square(v)
    plan = v.plan_pose_path(READY, [(p, None, True) for p in poses])
    assert len(plan.waypoints) > 4 * 5 and len(plan.keys) == 4
    previous = fr3.forward(READY, v.tcp)[:3, 3]
    for key, pose in zip(plan.keys, poses, strict=True):
        a, b = previous, pose[:3, 3]
        segment = plan.waypoints[:key + 1] if key == plan.keys[0] else \
            plan.waypoints[plan.keys[plan.keys.index(key) - 1] + 1:key + 1]
        assert max(v.line_deviation(q, (a, b)) for q in segment) < 1e-3
        previous = b


def test_pose_path_names_the_pose_it_cannot_reach(v):
    poses = _square(v)
    far = poses[0].copy()
    far[:3, 3] = [0.85, 0.8, 1.1]  # inside the box, beyond reach
    with pytest.raises(Rejected) as e:
        v.plan_pose_path(READY, [(poses[0], None, False), (far, None, False)])
    assert e.value.code == "unreachable" and e.value.message.startswith("Pose 2:")


def test_pose_path_linear_pose_cannot_also_set_the_elbow():
    from pydantic import ValidationError

    from handzone_franka.protocol import PathPose
    with pytest.raises(ValidationError):
        PathPose(position=[0.4, 0, 0.4], orientation=[1, 0, 0, 0], elbow=0.1, linear=True)
