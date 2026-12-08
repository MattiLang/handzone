/**
 * Robot-agnostic commands and state (robot:* events), for every robot type.
 *
 * Conventions: SI units (m, rad, s); poses in the robot base frame (for the FR3
 * x forward, y left, z up, right-handed; clients in left-handed engines convert
 * at their boundary); quaternions [x, y, z, w]; `speed` is a fraction (0, 1] of
 * the session's maximum dynamics, which the robot's driver fixes.
 *
 * A command is answered twice: the acknowledgement gives the `accepted` or
 * `rejected` result (with the command id), and `robot:result` gives the final
 * one (`succeeded`, `aborted` or `preempted`). Check `capabilities` in the
 * robot description before offering a command.
 */

/** joints: q. joint_path: waypoints. pose: position + orientation, any path. linear: position + orientation, straight TCP line. pose_path: poses, visited in order (capability move.pose_path). */
export type RobotTargetKind = 'joints' | 'joint_path' | 'pose' | 'linear' | 'pose_path'

/** One pose of a pose_path */
export type RobotPathPoseIn = {
	/** TCP position [x, y, z] in m */
	position: number[]
	/** TCP orientation quaternion [x, y, z, w] */
	orientation: number[]
	/** Joint 3 position [rad]; omitted = nearest to the previous pose. Not with linear. */
	elbow?: number
	/** Reach this pose along a straight TCP line from the previous one (default false: any path) */
	linear?: boolean
}

/** Target of a move or preview */
export type RobotTargetIn = {
	kind: RobotTargetKind
	/** Joint positions [rad] (kind joints) */
	q?: number[]
	/** Joint configurations [rad] passed in order (kind joint_path), at most 500 */
	waypoints?: number[][]
	/** TCP position [x, y, z] in m (kind pose and linear) */
	position?: number[]
	/** TCP orientation quaternion [x, y, z, w] (kind pose and linear) */
	orientation?: number[]
	/** Redundancy: joint 3 position [rad] for robots with the elbow capability (kind pose); omitted = nearest */
	elbow?: number
	/** TCP poses visited in order in one motion (kind pose_path), at most 50; each is solved from the previous one */
	poses?: RobotPathPoseIn[]
}

/** robot:move */
export type RobotMoveIn = {
	target: RobotTargetIn
	/** Fraction (0, 1] of the session's maximum dynamics (default 0.5) */
	speed?: number
}

/** robot:preview: validates a target and computes the joint motion without moving */
export type RobotPreviewIn = {
	target: RobotTargetIn
}

/** joint: joint velocities. cartesian: TCP twist in the base frame */
export type RobotJogMode = 'joint' | 'cartesian'

/** robot:jog: velocity with a time-to-live (deadman). Send again with the same id, e.g. every 50 ms while a button is held. */
export type RobotJogIn = {
	/** Chosen by the client, at most 40 characters; the same id keeps the jog going */
	id: string
	mode: RobotJogMode
	/** joint: one velocity per joint [rad/s]. cartesian: [vx, vy, vz, wx, wy, wz] in the base frame [m/s, rad/s] */
	velocity: number[]
	/** The robot decelerates to rest when no refresh arrives within this time [ms] (default 200, capped by the driver) */
	ttlMs?: number
}

export type RobotGripperAction = 'home' | 'open' | 'move' | 'grasp'

/** robot:gripper */
export type RobotGripperIn = {
	action: RobotGripperAction
	/** Width [m] for move, and for grasp of an object of known width */
	width?: number
	/** Grasp force [N] */
	force?: number
	/** Finger speed [m/s] */
	speed?: number
}

export type RobotCommand = 'move' | 'preview' | 'jog' | 'gripper' | 'recover'

export type RobotResultStatus = 'accepted' | 'rejected' | 'succeeded' | 'aborted' | 'preempted'

/** The answer to a command (acknowledgement) and its final result (robot:result) */
export type RobotResultOut = {
	/** Command id (for a jog, the client's id) */
	id: string
	command: RobotCommand
	status: RobotResultStatus
	/** Reason code, e.g. joint_limits, workspace, unreachable, stopped, not_supported (see the driver protocol) */
	code?: string
	/** Explanation written for people, can be shown in VR */
	message?: string
	/** Final joint configuration of a move or preview [rad] */
	qGoal?: number[]
	/** Joint waypoints of a preview [rad], for display */
	waypoints?: number[][]
	/** Preview of a pose_path: the joint configuration at each pose [rad] (also contained in waypoints) */
	poseQ?: number[][]
}

export type RobotSessionKind = 'simulated' | 'physical'

/** robot:description: sent on joining and when the robot (re)connects */
export type RobotDescriptionOut = {
	/** e.g. franka_research_3, universal_robots_ur */
	model: string
	sessionKind: RobotSessionKind
	/** Simulated, but run under the physical session's settings: show and treat it like a physical session. Absent = false */
	rehearsal?: boolean
	dof: number
	jointNames: string[]
	baseFrame: string
	tcpFrame: string
	/** Operating range [rad] */
	qMin: number[]
	qMax: number[]
	/** Maximum joint speeds [rad/s] */
	dqMax: number[]
	/** Fraction of the robot's dynamics that speed 1 corresponds to */
	maxDynamicsFactor: number
	/** Gripper opening [m]; absent without a gripper */
	gripperMaxWidth?: number
	/** move.joints, move.joint_path, move.pose, move.linear, move.pose_path, preview, jog.joint, jog.cartesian, elbow, recover, gripper */
	capabilities: string[]
}

/** robot:state: about 25 times per second */
export type RobotStateOut = {
	/** idle, moving, jogging, error, guiding, user_stopped, disconnected */
	mode: string
	/** Joint positions [rad] */
	q: number[]
	/** Joint velocities [rad/s] */
	dq: number[]
	/** TCP position [x, y, z] in m */
	tcpPosition: number[]
	/** TCP orientation quaternion [x, y, z, w] */
	tcpOrientation: number[]
	/** Gripper opening [m]; absent without a gripper */
	gripperWidth?: number
	gripperGrasped?: boolean
	/** Id of the running command */
	activeCommand?: string
	/** Robot error, written for people */
	error?: string
}
