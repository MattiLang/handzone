/*
 *The MIT License (MIT)
 * Copyright (c) 2025 NewMedia Centre - Delft University of Technology
 *
 * Permission is hereby granted, free of charge, to any person obtaining a copy of this software
 * and associated documentation files (the "Software"), to deal in the Software without restriction,
 * including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense,
 * and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so,
 * subject to the following conditions:
 *
 * The above copyright notice and this permission notice shall be included in all copies or substantial
 * portions of the Software.
 *
 * THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED
 * TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL
 * THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT,
 * TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
 */

/**
 * Robot-agnostic driver interface.
 *
 * The HANDZONe server talks to every robot through a RobotDriver: the FR3
 * through its driver service (ProtocolDriver, see drivers/franka/docs/protocol.md),
 * Universal Robots through URScript (UrDriver). Clients (Unity, Grasshopper)
 * therefore use one set of commands for all robots and read the robot's
 * capabilities from its description.
 *
 * Conventions: SI units (m, rad, s); poses in the robot base frame;
 * quaternions [x, y, z, w]; `speed` is a fraction (0, 1] of the session's
 * maximum dynamics, which the driver fixes.
 */

import type TypedEmitter from 'typed-emitter'

export type Vec3 = [number, number, number]
export type Quaternion = [number, number, number, number]

export type Capability =
	| 'move.joints' | 'move.joint_path' | 'move.pose' | 'move.linear'
	| 'preview' | 'jog.joint' | 'jog.cartesian' | 'elbow' | 'recover' | 'gripper'

export interface RobotDescription {
	/** e.g. franka_research_3, universal_robots_ur */
	model: string
	sessionKind: 'simulated' | 'physical'
	/** Simulated, but run under the physical session's settings: treat like a physical session */
	rehearsal: boolean
	dof: number
	jointNames: string[]
	baseFrame: string
	tcpFrame: string
	limits: { qMin: number[], qMax: number[], dqMax: number[] }
	/** Fraction of the robot's dynamics that `speed: 1` corresponds to */
	maxDynamicsFactor: number
	/** [m], or null without a gripper */
	gripperMaxWidth: number | null
	capabilities: Capability[]
}

export type RobotMode = 'idle' | 'moving' | 'jogging' | 'error' | 'guiding' | 'user_stopped' | 'disconnected'

export interface RobotState {
	/** [s] driver clock */
	time: number
	mode: RobotMode
	q: number[]
	dq: number[]
	tcpPosition: Vec3
	tcpOrientation: Quaternion
	gripperWidth: number | null
	gripperGrasped: boolean | null
	/** Id of the command that is running, if any */
	activeCommand: string | null
	/** Human-readable robot error, if any */
	error: string | null
}

export type MoveTarget =
	| { kind: 'joints', q: number[] }
	| { kind: 'joint_path', waypoints: number[][] }
	/** Any path; the driver chooses the joint configuration (nearest, or the given elbow) */
	| { kind: 'pose', position: Vec3, orientation: Quaternion, elbow?: number | null }
	/** Straight TCP line */
	| { kind: 'linear', position: Vec3, orientation: Quaternion }
	/** Poses visited in order, each solved from the previous one (capability move.pose_path) */
	| { kind: 'pose_path', poses: PathPose[] }

/** One pose of a pose_path: reached by any path, or along a straight TCP line (linear, keeps the previous elbow) */
export type PathPose = { position: Vec3, orientation: Quaternion, elbow?: number | null, linear?: boolean }

export type JogCommand =
	| { mode: 'joint', velocity: number[], ttlMs?: number }
	/** [vx, vy, vz, wx, wy, wz] in the base frame */
	| { mode: 'cartesian', velocity: number[], ttlMs?: number }

export type GripperCommand =
	| { action: 'home' | 'open' }
	| { action: 'move', width: number, speed?: number }
	| { action: 'grasp', width?: number, force?: number, speed?: number }

export type ResultStatus = 'accepted' | 'rejected' | 'succeeded' | 'aborted' | 'preempted'

/**
 * Reason codes. The driver protocol's codes, plus server-side ones:
 * not_supported (the robot lacks the capability) and driver_unavailable
 * (no connection to the robot or its driver).
 */
export type ReasonCode =
	| 'invalid_request' | 'stale_epoch' | 'robot_error' | 'joint_limits' | 'start_outside_joint_limits'
	| 'workspace' | 'unreachable' | 'gripper_unavailable' | 'gripper_failed' | 'busy' | 'stopped'
	| 'client_disconnected' | 'expired' | 'recovery_failed' | 'not_allowed' | 'path_deviation'
	| 'not_supported' | 'driver_unavailable' | 'not_started'

export interface CommandResult {
	status: ResultStatus
	code?: ReasonCode
	/** Written for people; can be shown in VR directly */
	message?: string
	/** Final joint configuration of a move or preview, when the driver knows it */
	qGoal?: number[]
	/** Joint waypoints of a preview, for display */
	waypoints?: number[][]
	/** Preview of a pose_path: the joint configuration at each pose */
	poseQ?: number[][]
}

/** A command in flight: `accepted` settles first (accepted or rejected), `done` with the final status. */
export interface CommandHandle {
	id: string
	accepted: Promise<CommandResult>
	done: Promise<CommandResult>
}

export type DriverEvents = {
	description: (description: RobotDescription) => void
	state: (state: RobotState) => void
	/** The connection to the robot or its driver changed */
	connection: (connected: boolean) => void
}

export interface RobotDriver extends TypedEmitter<DriverEvents> {
	readonly description: RobotDescription | null
	readonly state: RobotState | null
	readonly connected: boolean

	move(target: MoveTarget, options?: { speed?: number }): CommandHandle
	/** Validates a target (and computes IK) without moving. */
	preview(target: MoveTarget): Promise<CommandResult>
	/**
	 * Velocity with a time-to-live (deadman). Call again with the same id to
	 * keep moving; when calls stop, the robot decelerates after ttlMs.
	 */
	jog(command: JogCommand, id?: string): CommandHandle
	gripper(command: GripperCommand): CommandHandle
	/** Brings the arm (and gripper) to a controlled stop. Always allowed. */
	stop(): Promise<void>
	/** Clears a robot error (reflex). */
	recover(): CommandHandle
	close(): void
}

export const FINAL_STATUSES: ReadonlySet<ResultStatus> = new Set(['rejected', 'succeeded', 'aborted', 'preempted'])

/** A handle for a command that ended before reaching the robot. */
export const settledHandle = (id: string, result: CommandResult): CommandHandle => ({
	id,
	accepted: Promise.resolve(result),
	done: Promise.resolve(result),
})

/** Tracks one command's results and settles its promises in order. */
export class PendingCommand {
	readonly handle: CommandHandle
	private resolveAccepted!: (result: CommandResult) => void
	private resolveDone!: (result: CommandResult) => void
	acceptedSettled = false
	doneSettled = false

	constructor(id: string) {
		const accepted = new Promise<CommandResult>(resolve => { this.resolveAccepted = resolve })
		const done = new Promise<CommandResult>(resolve => { this.resolveDone = resolve })
		this.handle = { id, accepted, done }
	}

	/** Applies a result; returns true once the command is final. */
	update(result: CommandResult): boolean {
		if (this.doneSettled) return true
		if (!this.acceptedSettled) {
			this.acceptedSettled = true
			this.resolveAccepted(result.status === 'rejected' || result.status === 'accepted'
				? result
				: { ...result, status: 'accepted' })
		}
		if (FINAL_STATUSES.has(result.status)) {
			this.doneSettled = true
			this.resolveDone(result)
			return true
		}
		return false
	}
}
