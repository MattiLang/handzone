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
 * Who may command the robot of a session namespace.
 *
 * Rules:
 * - While a teacher has paused the robot, nobody may command it.
 * - Once a participant has taken the pendant, only that user (any of their
 *   connections, e.g. VR and Grasshopper) may command it.
 * - Without a pendant owner, any participant may command it (unchanged behaviour).
 * - Anyone may stop the robot, also while it is paused.
 * - When the pendant owner, or the participant who sent the last command,
 *   disconnects, the robot is stopped.
 *
 * This keeps a shared session coherent. It is not a safety function: the
 * robot's own safety system and emergency stop remain the protective measures.
 */

/** The parts of a robot connection this module needs. */
export interface ControlledRobot {
	paused: boolean
	stop(): Promise<void>
}

/** The parts of a namespace socket this module needs. */
export interface ControlSocket {
	id: string
	data: { user: { id: string, name?: string | null } }
}

export type Owner = { socketId: string, userId: string }

export class RobotControl {
	owner: Owner | null = null
	lastCommander: string | null = null

	constructor(private robot: ControlledRobot, private log: (message: string, meta?: object) => void = () => {}) { }

	/** Returns why the socket may not command the robot, or null if it may. */
	authorize(socket: ControlSocket): string | null {
		if (this.robot.paused) return 'The robot is paused by a teacher'
		if (this.owner && this.owner.userId !== socket.data.user.id) return 'Another participant has control of the robot'
		return null
	}

	/** Records that the socket sent a command, so it is stopped if that socket disconnects. */
	commanded(socket: ControlSocket) {
		this.lastCommander = socket.id
	}

	/** Gives the pendant to the socket. Returns false while the robot is paused. */
	takePendant(socket: ControlSocket): boolean {
		if (this.robot.paused) return false
		this.owner = { socketId: socket.id, userId: socket.data.user.id }
		return true
	}

	releasePendant() {
		this.owner = null
	}

	async stop(reason: string, meta?: object) {
		this.log(`Stopping robot: ${reason}`, meta)
		await this.robot.stop()
	}

	/**
	 * Handles a disconnecting socket: stops the robot if it was in control.
	 * Returns true if the pendant owner left (callers should announce the change).
	 */
	async disconnected(socket: ControlSocket): Promise<boolean> {
		const wasOwner = this.owner?.socketId === socket.id
		const wasCommander = this.lastCommander === socket.id
		if (wasOwner) this.owner = null
		if (wasCommander) this.lastCommander = null
		if (wasOwner || wasCommander) {
			await this.stop('controlling participant disconnected', { socket: socket.id, user: socket.data.user.id })
		}
		return wasOwner
	}
}

/**
 * Returns why the arguments of a robot command are unsafe to interpolate into a
 * robot program, or null if they are fine. Allowed: finite numbers, booleans,
 * numeric strings, null/undefined, and arrays or plain objects of those.
 * Functions (Socket.IO acknowledgement callbacks) are ignored.
 */
export const findInvalidArgument = (args: unknown[]): string | null => {
	const check = (value: unknown, path: string, depth: number): string | null => {
		if (depth > 4) return `${path} is nested too deeply`
		if (value === null || value === undefined || typeof value === 'boolean') return null
		if (typeof value === 'number') return Number.isFinite(value) ? null : `${path} is not a finite number`
		if (typeof value === 'string') return /^-?\d+(\.\d+)?$/.test(value) ? null : `${path} is not a number`
		if (Array.isArray(value)) {
			for (let i = 0; i < value.length; i++) {
				const error = check(value[i], `${path}[${i}]`, depth + 1)
				if (error) return error
			}
			return null
		}
		if (typeof value === 'object' && Object.getPrototypeOf(value) === Object.prototype) {
			for (const [key, item] of Object.entries(value)) {
				const error = check(item, `${path}.${key}`, depth + 1)
				if (error) return error
			}
			return null
		}
		return `${path} has an unsupported type`
	}
	for (let i = 0; i < args.length; i++) {
		if (typeof args[i] === 'function') continue
		const error = check(args[i], `argument ${i}`, 0)
		if (error) return error
	}
	return null
}

export type GuardOptions = {
	/** Allow the command without pendant ownership and while paused (stopping). */
	anyParticipant?: boolean
	/**
	 * Check authorization only, not the arguments: for commands that carry a robot
	 * program by design, or whose payload the handler validates itself.
	 */
	authorizationOnly?: boolean
	onReject?: (reason: string) => void
}

/**
 * Wraps a Socket.IO handler for a robot command with authorization and argument
 * checks. Rejected commands are not forwarded; if the last argument is an
 * acknowledgement callback it receives (false, reason).
 */
export const guard = <A extends unknown[]>(
	socket: ControlSocket,
	control: RobotControl,
	handler: (...args: A) => void,
	options: GuardOptions = {}
) => (...args: A): void => {
	const reason = (options.anyParticipant ? null : control.authorize(socket)) ?? (options.authorizationOnly ? null : findInvalidArgument(args))
	if (reason) {
		const callback = args[args.length - 1]
		if (typeof callback === 'function') callback(false, reason)
		options.onReject?.(reason)
		return
	}
	control.commanded(socket)
	handler(...args)
}
