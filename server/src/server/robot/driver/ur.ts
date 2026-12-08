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
 * RobotDriver for Universal Robots (CB3/e-Series) over URScript.
 *
 * Commands are sent as URScript to the controller's secondary/realtime
 * interface by the existing RobotConnection. That interface gives no command
 * feedback, so a command's progress is followed in the realtime stream: the
 * controller's program state shows when the motion starts and ends, and the
 * safety and robot modes show when it is interrupted. Validation (joint
 * limits, reachability) is done by the controller; a motion it refuses does
 * not start and ends with `not_started`.
 *
 * Differences from the FR3 driver: no preview, gripper or recover; a joint
 * path stops briefly at each waypoint (no blending); the final configuration
 * of a pose move is not known in advance.
 */

import { EventEmitter } from 'events'
import { randomUUID } from 'crypto'
import { quaternionToRotvec, rotvecToQuaternion } from './rotation'
import {
	PendingCommand, settledHandle,
	type CommandHandle, type CommandResult, type DriverEvents, type GripperCommand, type JogCommand,
	type MoveTarget, type RobotDescription, type RobotDriver, type RobotMode, type RobotState,
} from './types'

import type TypedEmitter from 'typed-emitter'
import type { RealtimeDataOut } from '@/types/Socket/Realtime'

/** The parts of RobotConnection this driver uses. */
export interface UrConnection {
	virtual: unknown
	send(script: string): Promise<void>
	on(event: 'realtime:parsed', listener: (data: RealtimeDataOut) => void): unknown
	off(event: 'realtime:parsed', listener: (data: RealtimeDataOut) => void): unknown
}

const DOF = 6
const JOINT_NAMES = ['shoulder_pan', 'shoulder_lift', 'elbow', 'wrist_1', 'wrist_2', 'wrist_3']

/** URScript defaults, used at speed 1 */
const MOVEJ = { a: 1.4, v: 1.05 }
const MOVEL = { a: 1.2, v: 0.25 }
const STOP_DECELERATION = 2.0
/** Jog limits */
const JOG = { jointSpeed: 1.0, jointAcceleration: 2.0, linearSpeed: 0.25, angularSpeed: 1.0, linearAcceleration: 1.0, maxTtlMs: 500 }

/** Realtime interface values (CB3 / e-Series client interface) */
const PROGRAM_RUNNING = 2
const ROBOT_MODE_RUNNING = 7
const SAFETY_MODES: Record<number, string | null> = {
	1: null, // normal
	2: null, // reduced
	3: 'Protective stop',
	4: 'Recovery mode',
	5: 'Safeguard stop',
	6: 'System emergency stop',
	7: 'Robot emergency stop',
	8: 'Safety violation',
	9: 'Safety fault',
}

/** How long a command may take to start before it counts as refused [ms] */
const START_TIMEOUT = 1500

const fmt = (values: number[]) => values.map(v => Number(v.toFixed(6))).join(',')
const finite = (values: number[]) => values.every(v => typeof v === 'number' && Number.isFinite(v))
const clamp = (v: number, limit: number) => Math.max(-limit, Math.min(limit, v))

type Active = {
	pending: PendingCommand
	kind: 'move' | 'jog'
	sentAt: number
	started: boolean
	stoppedSamples: number
	ttlMs: number
}

export class UrDriver extends (EventEmitter as new () => TypedEmitter<DriverEvents>) implements RobotDriver {
	readonly description: RobotDescription
	state: RobotState | null = null
	private active: Active | null = null
	private readonly listener = (data: RealtimeDataOut) => this.update(data)

	constructor(private connection: UrConnection, private now: () => number = Date.now) {
		super()
		const twoPi = 2 * Math.PI
		this.description = {
			model: 'universal_robots_ur',
			sessionKind: connection.virtual ? 'simulated' : 'physical',
			rehearsal: false,
			dof: DOF,
			jointNames: JOINT_NAMES,
			baseFrame: 'base',
			tcpFrame: 'tool0',
			limits: { qMin: Array(DOF).fill(-twoPi), qMax: Array(DOF).fill(twoPi), dqMax: Array(DOF).fill(Math.PI) },
			maxDynamicsFactor: 1,
			gripperMaxWidth: null,
			capabilities: ['move.joints', 'move.joint_path', 'move.pose', 'move.linear', 'jog.joint', 'jog.cartesian'],
		}
		connection.on('realtime:parsed', this.listener)
	}

	get connected() {
		return true
	}

	// --- commands ---------------------------------------------------------------

	move(target: MoveTarget, options: { speed?: number } = {}): CommandHandle {
		const id = randomUUID()
		const speed = options.speed ?? 0.5
		if (!(speed > 0 && speed <= 1)) return this.invalid(id, 'speed must be in (0, 1].')
		const j = { a: MOVEJ.a * speed, v: MOVEJ.v * speed }
		const l = { a: MOVEL.a * speed, v: MOVEL.v * speed }
		let script: string
		switch (target.kind) {
			case 'joints':
				if (!this.validJoints(target.q)) return this.invalid(id, `q needs ${DOF} finite values.`)
				script = `movej([${fmt(target.q)}],a=${fmt([j.a])},v=${fmt([j.v])})\n`
				break
			case 'joint_path': {
				const waypoints = target.waypoints
				if (waypoints.length === 0 || waypoints.length > 500 || !waypoints.every(q => this.validJoints(q))) {
					return this.invalid(id, `waypoints needs 1 to 500 configurations of ${DOF} finite values.`)
				}
				script = `def handzone_path():\n${waypoints.map(q => `  movej([${fmt(q)}],a=${fmt([j.a])},v=${fmt([j.v])})\n`).join('')}end\n`
				break
			}
			case 'pose':
			case 'linear': {
				const pose = this.pose(target.position, target.orientation)
				if (!pose) return this.invalid(id, 'position needs 3 and orientation 4 finite values (a non-zero quaternion).')
				if (target.kind === 'pose' && target.elbow != null) {
					return settledHandle(id, { status: 'rejected', code: 'not_supported', message: 'This robot does not take an elbow setting.' })
				}
				script = target.kind === 'pose'
					? `movej(p[${fmt(pose)}],a=${fmt([j.a])},v=${fmt([j.v])})\n`
					: `movel(p[${fmt(pose)}],a=${fmt([l.a])},v=${fmt([l.v])})\n`
				break
			}
			case 'pose_path':
				return settledHandle(id, { status: 'rejected', code: 'not_supported', message: 'This robot does not take pose paths.' })
			default:
				return this.invalid(id, 'Unknown target kind.')
		}
		return this.start(id, 'move', script, 0)
	}

	async preview(): Promise<CommandResult> {
		return { status: 'rejected', code: 'not_supported', message: 'This robot cannot preview motions.' }
	}

	jog(command: JogCommand, id: string = randomUUID()): CommandHandle {
		const ttlMs = Math.min(command.ttlMs ?? 200, JOG.maxTtlMs)
		const v = command.velocity
		const t = fmt([ttlMs / 1000])
		let script: string
		if (command.mode === 'joint') {
			if (!this.validJoints(v)) return this.invalid(id, `joint jog needs ${DOF} finite velocities.`)
			script = `speedj([${fmt(v.map(x => clamp(x, JOG.jointSpeed)))}],a=${fmt([JOG.jointAcceleration])},t=${t})\n`
		} else {
			if (v.length !== 6 || !finite(v)) return this.invalid(id, 'cartesian jog needs 6 finite values.')
			const linear = Math.hypot(v[0]!, v[1]!, v[2]!)
			const angular = Math.hypot(v[3]!, v[4]!, v[5]!)
			const scale = Math.min(1, linear > 0 ? JOG.linearSpeed / linear : 1, angular > 0 ? JOG.angularSpeed / angular : 1)
			script = `speedl([${fmt(v.map(x => x * scale))}],a=${fmt([JOG.linearAcceleration])},t=${t})\n`
		}
		if (this.active?.kind === 'jog' && this.active.pending.handle.id === id) {
			// refresh: the running speed command is replaced by the new one
			this.active.sentAt = this.now()
			this.active.ttlMs = ttlMs
			this.active.stoppedSamples = 0
			this.connection.send(script)
			return this.active.pending.handle
		}
		return this.start(id, 'jog', script, ttlMs)
	}

	gripper(command: GripperCommand): CommandHandle {
		void command
		return settledHandle(randomUUID(), { status: 'rejected', code: 'not_supported', message: 'This robot has no gripper control in HANDZONe.' })
	}

	recover(): CommandHandle {
		return settledHandle(randomUUID(), { status: 'rejected', code: 'not_supported', message: 'Clear robot errors on the teach pendant.' })
	}

	async stop(): Promise<void> {
		this.finish({ status: 'aborted', code: 'stopped', message: 'Stopped.' })
		await this.connection.send(`stopj(${STOP_DECELERATION})\n`)
	}

	close() {
		this.connection.off('realtime:parsed', this.listener)
		this.finish({ status: 'aborted', code: 'driver_unavailable', message: 'The connection to the robot was closed.' })
	}

	// --- progress from the realtime stream ----------------------------------------

	private update(data: RealtimeDataOut) {
		const safety = data.safety_mode in SAFETY_MODES ? SAFETY_MODES[data.safety_mode]! : `Safety mode ${data.safety_mode}`
		const notRunning = data.robot_mode !== ROBOT_MODE_RUNNING ? `Robot is not running (robot mode ${data.robot_mode})` : null
		const error = safety ?? notRunning
		const running = data.program_state === PROGRAM_RUNNING

		const active = this.active
		if (active) {
			if (error) {
				this.finish({ status: 'aborted', code: 'robot_error', message: error })
			} else if (running) {
				active.started = true
				active.stoppedSamples = 0
			} else if (active.started) {
				// require two samples, so a program being replaced by the next one does not count
				active.stoppedSamples++
				const refreshed = active.kind === 'jog' && this.now() - active.sentAt < active.ttlMs
				if (active.stoppedSamples >= 2 && !refreshed) {
					this.finish(active.kind === 'jog' ? { status: 'succeeded', code: 'expired' } : { status: 'succeeded' })
				}
			} else if (this.now() - active.sentAt > START_TIMEOUT) {
				this.finish({ status: 'aborted', code: 'not_started', message: 'The robot did not start the motion. Check the teach pendant for a message.' })
			}
		}

		let mode: RobotMode = 'idle'
		if (error) mode = 'error'
		else if (this.active) mode = this.active.kind === 'jog' ? 'jogging' : 'moving'
		else if (running) mode = 'moving'

		const tool = data.tool_vector_actual
		this.state = {
			time: data.time,
			mode,
			q: data.q_actual,
			dq: data.qd_actual,
			tcpPosition: [tool[0]!, tool[1]!, tool[2]!],
			tcpOrientation: rotvecToQuaternion(tool.slice(3, 6)),
			gripperWidth: null,
			gripperGrasped: null,
			activeCommand: this.active?.pending.handle.id ?? null,
			error,
		}
		this.emit('state', this.state)
	}

	// --- helpers ------------------------------------------------------------------

	private start(id: string, kind: Active['kind'], script: string, ttlMs: number): CommandHandle {
		if (this.state?.mode === 'error') {
			return settledHandle(id, { status: 'rejected', code: 'robot_error', message: this.state.error ?? 'The robot is in an error state.' })
		}
		this.finish({ status: 'preempted' })
		const pending = new PendingCommand(id)
		pending.update({ status: 'accepted' })
		this.active = { pending, kind, sentAt: this.now(), started: false, stoppedSamples: 0, ttlMs }
		this.connection.send(script)
		return pending.handle
	}

	private finish(result: CommandResult) {
		const active = this.active
		if (!active) return
		this.active = null
		active.pending.update(result)
	}

	private validJoints(q: number[]) {
		return Array.isArray(q) && q.length === DOF && finite(q)
	}

	private pose(position: number[], orientation: number[]): number[] | null {
		if (position?.length !== 3 || orientation?.length !== 4 || !finite(position) || !finite(orientation)) return null
		try {
			return [...position, ...quaternionToRotvec(orientation as [number, number, number, number])]
		} catch {
			return null
		}
	}

	private invalid(id: string, message: string): CommandHandle {
		return settledHandle(id, { status: 'rejected', code: 'invalid_request', message })
	}
}
