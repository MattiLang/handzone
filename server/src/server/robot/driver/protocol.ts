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
 * RobotDriver over the HANDZONe driver protocol (WebSocket + JSON), as served
 * by drivers/franka. See drivers/franka/docs/protocol.md.
 *
 * The connection is kept open and re-established after a loss. The driver
 * stops the arm itself when this connection drops; commands still in flight
 * then end with `driver_unavailable`.
 */

import { EventEmitter } from 'events'
import { randomUUID } from 'crypto'
import WebSocket from 'ws'
import {
	PendingCommand, settledHandle,
	type CommandHandle, type CommandResult, type DriverEvents, type GripperCommand, type JogCommand,
	type MoveTarget, type ReasonCode, type RobotDescription, type RobotDriver, type RobotState,
} from './types'

import type TypedEmitter from 'typed-emitter'

export const PROTOCOL_VERSION = '0.1'

type Log = {
	info: (message: string, meta?: object) => void
	warn: (message: string, meta?: object) => void
	error: (message: string, meta?: object) => void
}

export type ProtocolDriverOptions = {
	/** Delay before reconnecting [ms] */
	reconnectDelay?: number
	/** How long stop() waits for the driver's confirmation [ms] */
	stopTimeout?: number
	/** For tests */
	createSocket?: (url: string) => WebSocket
}

// --- wire format (snake_case) ---------------------------------------------------

type WireResult = {
	type: 'result', id: string | null, status: CommandResult['status'], code?: ReasonCode | null,
	message?: string | null, q_goal?: number[] | null, waypoints?: number[][] | null, pose_q?: number[][] | null,
}

type WireDescription = {
	type: 'description', protocol_version: string, model: string, session_kind: RobotDescription['sessionKind'], rehearsal?: boolean,
	dof: number, joint_names: string[], base_frame: string, tcp_frame: string,
	limits: { q_min: number[], q_max: number[], dq_max: number[] },
	max_dynamics_factor: number, gripper_max_width?: number | null, capabilities: RobotDescription['capabilities'],
	epoch: number,
}

type WireState = {
	type: 'state', seq: number, time: number, epoch: number, mode: RobotState['mode'],
	q: number[], dq: number[], tcp_position: RobotState['tcpPosition'], tcp_orientation: RobotState['tcpOrientation'],
	elbow: number, gripper_width?: number | null, gripper_grasped?: boolean | null,
	active_command?: string | null, error?: string | null,
}

type WireMessage = WireResult | WireDescription | WireState | { type: '_unknown' }

const toResult = (msg: WireResult): CommandResult => {
	const result: CommandResult = { status: msg.status }
	if (msg.code) result.code = msg.code
	if (msg.message) result.message = msg.message
	if (msg.q_goal) result.qGoal = msg.q_goal
	if (msg.waypoints) result.waypoints = msg.waypoints
	if (msg.pose_q) result.poseQ = msg.pose_q
	return result
}

const toDescription = (msg: WireDescription): RobotDescription => ({
	model: msg.model,
	sessionKind: msg.session_kind,
	rehearsal: msg.rehearsal ?? false,
	dof: msg.dof,
	jointNames: msg.joint_names,
	baseFrame: msg.base_frame,
	tcpFrame: msg.tcp_frame,
	limits: { qMin: msg.limits.q_min, qMax: msg.limits.q_max, dqMax: msg.limits.dq_max },
	maxDynamicsFactor: msg.max_dynamics_factor,
	gripperMaxWidth: msg.gripper_max_width ?? null,
	capabilities: msg.capabilities,
})

const toState = (msg: WireState): RobotState => ({
	time: msg.time,
	mode: msg.mode,
	q: msg.q,
	dq: msg.dq,
	tcpPosition: msg.tcp_position,
	tcpOrientation: msg.tcp_orientation,
	gripperWidth: msg.gripper_width ?? null,
	gripperGrasped: msg.gripper_grasped ?? null,
	activeCommand: msg.active_command ?? null,
	error: msg.error ?? null,
})

const toWireTarget = (target: MoveTarget): Record<string, unknown> => {
	switch (target.kind) {
		case 'pose': return { ...target, elbow: target.elbow ?? null }
		case 'pose_path': return {
			kind: 'pose_path',
			poses: target.poses.map(p => ({
				position: p.position, orientation: p.orientation, linear: p.linear ?? false,
				...(p.linear ? {} : { elbow: p.elbow ?? null }),
			})),
		}
		default: return { ...target }
	}
}

export class ProtocolDriver extends (EventEmitter as new () => TypedEmitter<DriverEvents>) implements RobotDriver {
	description: RobotDescription | null = null
	state: RobotState | null = null
	epoch = 0
	/** The epoch each running jog started in (its refreshes carry it) */
	private jogEpochs = new Map<string, number>()

	private ws: WebSocket | null = null
	private open = false
	private closed = false
	private reconnectTimer: NodeJS.Timeout | null = null
	private pending = new Map<string, PendingCommand>()
	private options: Required<Omit<ProtocolDriverOptions, 'createSocket'>> & Pick<ProtocolDriverOptions, 'createSocket'>

	constructor(readonly url: string, private log: Log, options: ProtocolDriverOptions = {}) {
		super()
		this.options = { reconnectDelay: 2000, stopTimeout: 3000, ...options }
		this.connect()
	}

	/** True once the driver has described itself on the current connection. */
	get connected() {
		return this.open && this.description !== null
	}

	// --- commands ---------------------------------------------------------------

	move(target: MoveTarget, options: { speed?: number } = {}): CommandHandle {
		const id = randomUUID()
		return this.command(id, { type: 'move', id, target: toWireTarget(target), speed: options.speed ?? 0.5 })
	}

	async preview(target: MoveTarget): Promise<CommandResult> {
		const id = randomUUID()
		return this.command(id, { type: 'preview', id, target: toWireTarget(target) }, false).done
	}

	jog(command: JogCommand, id: string = randomUUID()): CommandHandle {
		const existing = this.pending.get(id)
		const message = { type: 'jog', id, mode: command.mode, velocity: command.velocity, ttl_ms: command.ttlMs ?? 200 }
		if (existing) {
			// refresh: the driver answers a refresh only if it ends the jog. It keeps the epoch the jog
			// started in, so a refresh sent after a stop is stale and can never move the arm again.
			this.sendRaw({ ...message, epoch: this.jogEpochs.get(id) ?? this.epoch })
			return existing.handle
		}
		const handle = this.command(id, message)
		this.jogEpochs.set(id, this.epoch)
		handle.done.then(() => this.jogEpochs.delete(id))
		return handle
	}

	gripper(command: GripperCommand): CommandHandle {
		const id = randomUUID()
		return this.command(id, { type: 'gripper', id, ...command })
	}

	recover(): CommandHandle {
		const id = randomUUID()
		return this.command(id, { type: 'recover', id })
	}

	async stop(): Promise<void> {
		const id = randomUUID()
		const handle = this.command(id, { type: 'stop', id }, false)
		const timeout = new Promise<CommandResult>(resolve => setTimeout(() => resolve({ status: 'aborted' }), this.options.stopTimeout))
		const result = await Promise.race([handle.done, timeout])
		if (result.status !== 'succeeded') {
			this.log.error('The robot driver did not confirm the stop', { result, url: this.url })
			throw new Error(result.message ?? 'The robot driver did not confirm the stop')
		}
	}

	close() {
		this.closed = true
		if (this.reconnectTimer) clearTimeout(this.reconnectTimer)
		this.ws?.close()
		this.failPending('The connection to the robot driver was closed.')
	}

	// --- connection --------------------------------------------------------------

	private command(id: string, message: Record<string, unknown>, withEpoch = true): CommandHandle {
		if (!this.connected) {
			return settledHandle(id, { status: 'rejected', code: 'driver_unavailable', message: 'The robot driver is not connected.' })
		}
		const pending = new PendingCommand(id)
		this.pending.set(id, pending)
		pending.handle.done.then(() => this.pending.delete(id))
		this.sendRaw(withEpoch ? { ...message, epoch: this.epoch } : message)
		return pending.handle
	}

	private sendRaw(message: Record<string, unknown>) {
		this.ws?.send(JSON.stringify(message))
	}

	private connect() {
		if (this.closed) return
		const ws = this.options.createSocket ? this.options.createSocket(this.url) : new WebSocket(this.url)
		this.ws = ws

		ws.on('open', () => {
			this.open = true
			this.log.info('Connected to the robot driver', { url: this.url })
		})
		ws.on('message', (data) => this.receive(data.toString()))
		ws.on('error', (error) => {
			// a close event follows; only log the reason
			this.log.warn(`Robot driver connection error: ${error.message}`, { url: this.url })
		})
		ws.on('close', () => {
			const wasConnected = this.connected
			this.open = false
			this.ws = null
			this.description = null
			if (this.state) {
				this.state = { ...this.state, mode: 'disconnected', activeCommand: null }
				this.emit('state', this.state)
			}
			this.failPending('The connection to the robot driver was lost. The driver stops the robot.')
			if (wasConnected) this.emit('connection', false)
			if (!this.closed) {
				this.reconnectTimer = setTimeout(() => this.connect(), this.options.reconnectDelay)
			}
		})
	}

	private receive(raw: string) {
		let msg: WireMessage
		try {
			msg = JSON.parse(raw) as WireMessage
		} catch {
			this.log.warn('Ignoring a malformed message from the robot driver', { url: this.url })
			return
		}
		switch (msg.type) {
			case 'description': {
				if (msg.protocol_version !== PROTOCOL_VERSION) {
					this.log.error(`Unsupported driver protocol ${msg.protocol_version} (expected ${PROTOCOL_VERSION}); disconnecting`, { url: this.url })
					this.closed = true
					this.ws?.close()
					return
				}
				const first = this.description === null
				this.description = toDescription(msg)
				this.epoch = msg.epoch
				this.emit('description', this.description)
				if (first) this.emit('connection', true)
				break
			}
			case 'state':
				this.epoch = msg.epoch
				this.state = toState(msg)
				this.emit('state', this.state)
				break
			case 'result': {
				const pending = msg.id ? this.pending.get(msg.id) : undefined
				if (pending) pending.update(toResult(msg))
				break
			}
			default:
				this.log.warn(`Ignoring an unknown message type from the robot driver: ${String(msg.type)}`, { url: this.url })
		}
	}

	private failPending(message: string) {
		for (const pending of this.pending.values()) {
			pending.update({ status: 'aborted', code: 'driver_unavailable', message })
		}
		this.pending.clear()
	}
}
