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
 * robot:* events: robot-agnostic commands, forwarded to the session robot's
 * RobotDriver (see server/src/server/robot/driver/types.ts and
 * schema/src/Socket/Robot.ts). The same control rules as for the URScript
 * events apply (see control.ts).
 */

// import dependencies
import { z } from 'zod'
import { guard } from './control'

// import types
import type { Socket } from 'socket.io'
import type { Logger } from 'winston'
import type { NamespaceClientToServerEvents, NamespaceServerToClientEvents, InterServerEvents, NamespaceSocketData } from './interface'
import type { RobotControl } from './control'
import type { RobotConnection } from '@/server/robot/connection'
import type { CommandHandle, CommandResult, MoveTarget, RobotDescription, RobotState } from '@/server/robot/driver/types'
import type { RobotDescriptionOut, RobotResultOut, RobotStateOut } from '@/types/Socket/Robot'

type RobotSocket = Socket<NamespaceClientToServerEvents, NamespaceServerToClientEvents, InterServerEvents, NamespaceSocketData>

// --- payload validation ------------------------------------------------------------

const finite = z.number().finite()
const joints = z.array(finite).min(1).max(12)
const vec3 = z.array(finite).length(3)
const quaternion = z.array(finite).length(4).refine(q => Math.hypot(...q) > 1e-6, 'orientation must be a non-zero quaternion')

const Target = z.discriminatedUnion('kind', [
	z.object({ kind: z.literal('joints'), q: joints }),
	z.object({ kind: z.literal('joint_path'), waypoints: z.array(joints).min(1).max(500) }),
	z.object({ kind: z.literal('pose'), position: vec3, orientation: quaternion, elbow: finite.optional() }),
	z.object({ kind: z.literal('linear'), position: vec3, orientation: quaternion }),
	z.object({
		kind: z.literal('pose_path'),
		poses: z.array(z.object({ position: vec3, orientation: quaternion, elbow: finite.optional(), linear: z.boolean().optional() })
			.refine(p => !(p.linear && p.elbow !== undefined), 'a linear pose keeps the previous elbow: omit elbow')).min(1).max(50),
	}),
])
const Move = z.object({ target: Target, speed: z.number().gt(0).lte(1).optional() })
const Preview = z.object({ target: Target })
const Jog = z.object({
	id: z.string().min(1).max(40),
	mode: z.enum(['joint', 'cartesian']),
	velocity: z.array(finite).min(6).max(12),
	ttlMs: z.number().int().min(20).max(2000).optional(),
})
const Gripper = z.discriminatedUnion('action', [
	z.object({ action: z.literal('home') }),
	z.object({ action: z.literal('open') }),
	z.object({ action: z.literal('move'), width: finite.nonnegative(), speed: finite.positive().optional() }),
	z.object({ action: z.literal('grasp'), width: finite.nonnegative().optional(), force: finite.positive().optional(), speed: finite.positive().optional() }),
])

/** The acknowledgement callback, or a no-op if a client sent none */
const ackOf = <T extends (...args: never[]) => void>(callback: T | undefined | null): T =>
	(typeof callback === 'function' ? callback : (() => {}) as unknown as T)

const describeError = (error: z.ZodError) =>
	error.issues.map(issue => `${issue.path.join('.') || 'payload'}: ${issue.message}`).join('; ')

// --- conversion to the client schema ------------------------------------------------

export const toResultOut = (command: RobotResultOut['command'], id: string, result: CommandResult): RobotResultOut => ({
	id,
	command,
	status: result.status,
	...(result.code ? { code: result.code } : {}),
	...(result.message ? { message: result.message } : {}),
	...(result.qGoal ? { qGoal: result.qGoal } : {}),
	...(result.waypoints ? { waypoints: result.waypoints } : {}),
	...(result.poseQ ? { poseQ: result.poseQ } : {}),
})

export const toDescriptionOut = (d: RobotDescription): RobotDescriptionOut => ({
	model: d.model,
	sessionKind: d.sessionKind,
	...(d.rehearsal ? { rehearsal: true } : {}),
	dof: d.dof,
	jointNames: d.jointNames,
	baseFrame: d.baseFrame,
	tcpFrame: d.tcpFrame,
	qMin: d.limits.qMin,
	qMax: d.limits.qMax,
	dqMax: d.limits.dqMax,
	maxDynamicsFactor: d.maxDynamicsFactor,
	...(d.gripperMaxWidth !== null ? { gripperMaxWidth: d.gripperMaxWidth } : {}),
	capabilities: d.capabilities,
})

export const toStateOut = (s: RobotState): RobotStateOut => ({
	mode: s.mode,
	q: s.q,
	dq: s.dq,
	tcpPosition: s.tcpPosition,
	tcpOrientation: s.tcpOrientation,
	...(s.gripperWidth !== null ? { gripperWidth: s.gripperWidth } : {}),
	...(s.gripperGrasped !== null ? { gripperGrasped: s.gripperGrasped } : {}),
	...(s.activeCommand ? { activeCommand: s.activeCommand } : {}),
	...(s.error ? { error: s.error } : {}),
})

// --- events ---------------------------------------------------------------------------

export const handleRobotEvents = (socket: RobotSocket, robot: RobotConnection, control: RobotControl, logger: Logger) => {
	const driver = robot.driver
	const onReject = (reason: string) => logger.warn(`Rejected robot command: ${reason}`, { user: socket.data.user.id })
	const jogs = new WeakSet<CommandHandle>()
	// Client jog ids that have ended. A pendant refreshes until it sees the result, so refreshes can
	// arrive after a stop: they are dropped, so a stopped jog never starts again under the same id.
	const endedJogs = new Set<string>()

	/**
	 * Answers the acknowledgement with the first result and sends the final one
	 * as robot:result (unless the acknowledgement already carried it).
	 */
	const follow = (command: RobotResultOut['command'], handle: CommandHandle, callback?: (success: true, payload: RobotResultOut) => void, clientId = handle.id) => {
		handle.accepted.then(result => callback?.(true, toResultOut(command, clientId, result)))
		handle.done.then(result => {
			if (result.status === 'rejected' && callback) return
			if (socket.connected) socket.emit('robot:result', toResultOut(command, clientId, result))
		})
	}

	socket.on('robot:move', guard(socket, control, (payload, ack) => {
		const callback = ackOf(ack)
		const parsed = Move.safeParse(payload)
		if (!parsed.success) return callback(false, describeError(parsed.error))
		follow('move', driver.move(parsed.data.target as MoveTarget, { speed: parsed.data.speed }), callback)
	}, { authorizationOnly: true, onReject }))

	// previewing moves nothing, but follows the same rules so only the controlling participant plans motions
	socket.on('robot:preview', guard(socket, control, (payload, ack) => {
		const callback = ackOf(ack)
		const parsed = Preview.safeParse(payload)
		if (!parsed.success) return callback(false, describeError(parsed.error))
		driver.preview(parsed.data.target as MoveTarget).then(result => callback(true, toResultOut('preview', '', result)))
	}, { authorizationOnly: true, onReject }))

	socket.on('robot:jog', guard(socket, control, (payload) => {
		const parsed = Jog.safeParse(payload)
		if (!parsed.success) {
			socket.emit('robot:result', { id: String((payload as { id?: unknown })?.id ?? ''), command: 'jog', status: 'rejected', code: 'invalid_request', message: describeError(parsed.error) })
			return
		}
		const { id, ...command } = parsed.data
		if (endedJogs.has(id)) return
		// prefix the id, so jogs of different participants never share one
		const handle = driver.jog(command, `${socket.id}:${id}`)
		if (!jogs.has(handle)) {
			jogs.add(handle)
			handle.done.finally(() => {
				jogs.delete(handle)
				endedJogs.add(id)
				if (endedJogs.size > 256) endedJogs.delete(endedJogs.values().next().value!)
			})
			follow('jog', handle, undefined, id)
		}
	}, { authorizationOnly: true, onReject: reason => {
		onReject(reason)
		socket.emit('robot:result', { id: '', command: 'jog', status: 'rejected', code: 'not_allowed', message: reason })
	} }))

	socket.on('robot:gripper', guard(socket, control, (payload, ack) => {
		const callback = ackOf(ack)
		const parsed = Gripper.safeParse(payload)
		if (!parsed.success) return callback(false, describeError(parsed.error))
		follow('gripper', driver.gripper(parsed.data), callback)
	}, { authorizationOnly: true, onReject }))

	// stopping is allowed for everyone, also while the robot is paused
	// (motion:emergency_stop is the stop button of the virtual teach pendant)
	socket.on('motion:emergency_stop', () => {
		control.stop(`stop requested (motion:emergency_stop from ${socket.data.user.id})`, { user: socket.data.user.id })
			.catch((e: Error) => logger.error('Could not stop the robot', { error: e.message }))
	})
	socket.on('robot:stop', (callback) => {
		control.stop(`stop requested (robot:stop from ${socket.data.user.id})`, { user: socket.data.user.id })
			.then(() => typeof callback === 'function' && callback(true, null))
			.catch((e: Error) => typeof callback === 'function' && callback(false, e.message))
	})

	socket.on('robot:recover', guard(socket, control, (ack) => {
		const callback = ackOf(ack)
		// clearing an error on a physical robot (or in a rehearsal of one) is a teacher's decision
		const physical = driver.description?.sessionKind !== 'simulated' || driver.description?.rehearsal
		if (physical && !socket.data.user.admin) {
			return callback(false, 'Only a teacher can clear errors on the physical robot.')
		}
		follow('recover', driver.recover(), callback)
	}, { authorizationOnly: true, onReject }))

	// describe the robot to the new participant
	if (driver.description) socket.emit('robot:description', toDescriptionOut(driver.description))
}

/**
 * Sends the robot's description to everyone when it (re)connects, and its state
 * at about 25 Hz. Returns a function that stops both.
 */
export const broadcastRobot = (emit: {
	description: (payload: RobotDescriptionOut) => void
	state: (payload: RobotStateOut) => void
}, robot: RobotConnection, intervalMs = 40) => {
	const onDescription = (description: RobotDescription) => emit.description(toDescriptionOut(description))
	robot.driver.on('description', onDescription)
	let last: RobotState | null = null
	const timer = setInterval(() => {
		const state = robot.driver.state
		if (state && state !== last) {
			last = state
			emit.state(toStateOut(state))
		}
	}, intervalMs)
	return () => {
		clearInterval(timer)
		robot.driver.off('description', onDescription)
	}
}
