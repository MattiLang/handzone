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

// import dependencies
import { Server } from 'socket.io'
import { z } from 'zod'
import { initNamespace } from './namespace'
import { robots } from '@/server/robot'
import { docker } from '@/server/docker'
import { verifyPin } from '@/server/db/pin'
import { currentDevLoginBlocker, isDevUser, withDevAdmin } from '@/server/db/dev-login'
import { generateAccessToken } from '@/server/db/jwt'
import { chooseRealSession } from './real-session'
import { publicRobotInfo, listBookings, BOOKING_LOOKAHEAD_MS } from './robot-info'
import { env } from '@/server/environment'
import { socketLogger as logger } from '../logger'
import { prisma } from '@/server/db'

// import types
import type {
	ClientToServerEvents,
	ServerToClientEvents,
	InterServerEvents,
	SocketData,
	NamespaceClientToServerEvents,
	NamespaceServerToClientEvents,
	NamespaceSocketData,
	RobotNamespace,
	CallbackFn
} from './interface'
import type { Namespace } from 'socket.io'
import type { RobotSession, SessionType, JoinSessionOut } from '@/types/Socket/Index'
import type { RobotConnection } from '../robot/connection'

/** A virtual robot request (virtual:robot) */
const VirtualRobot = z.object({
	type: z.enum(['exercises', 'sandbox']),
	model: z.enum(['universal_robots_ur', 'franka_research_3']),
})

/** How long a simulated FR3 container may take to start and describe itself */
const VIRTUAL_FRANKA_START_MS = 60_000

// create socket.io server
export const init = () => {
	// create server instance
	const server = new Server<ClientToServerEvents, ServerToClientEvents, InterServerEvents, SocketData>({
		serveClient: true,
		maxHttpBufferSize: 1e8,
		cors: {
			origin: true,
			methods: ['GET', 'POST'],
			credentials: true
		}
	})

	// set up the index server middleware
	server.use((socket, next) => {
		logger.http(`Incoming connection from ${socket.handshake.address}`)

		// get the otp pin and signature
		const otp = socket.handshake.auth.pin as string
		const signature = socket.handshake.auth.signature as string

		// check if the pin is valid
		verifyPin(otp, signature).then(user => {
			if (!user) return next(new Error('Pin not claimed'))
			const devBlocker = isDevUser(user.id) ? currentDevLoginBlocker(socket.handshake.address) : null
			if (devBlocker) return next(new Error(`Development login refused: ${devBlocker}`))

			// attach the user to the socket
			socket.data.user = withDevAdmin(user)
			return next()
		}).catch(e => {
			logger.warn('Could not authenticate user', { error: e })
			return next(new Error('User not authenticated'))
		})
	})

	// forward read and write events
	robots.on('join', (robot) => {
		// create the namespace if it doesn't exist
		if (!namespaces.has(robot.info.name)) {
			const { nsp, dispose } = initNamespace((server.of(`/${robot.info.name}`) as unknown) as Namespace<NamespaceClientToServerEvents, NamespaceServerToClientEvents, InterServerEvents, NamespaceSocketData>, robot, logger.child({ entity: 'namespace', robot: robot.info, label: `SOCKET:NSP:${robot.info.name}` }), {
				onVirtualSessionEmpty: () => {
					// a virtual FR3's driver client reconnects by itself: close it before its container goes
					robots.closeVirtualDriver(robot.info.name)
					docker.closeVirtualRobot(robot.info.name)
				},
			})
			namespaces.set(robot.info.name, { robot, nsp, dispose })
		}

		// send the new robot list if the robot is virtual
		if (robot.virtual) {
			// filter the namespaces for virtual robots
			const sessions: RobotSession[] = Array.from(namespaces.values()).filter(n => n.robot.virtual).map(n => ({
				...publicRobotInfo(n.robot.info),
				type: n.robot.virtual ?? 'sandbox',
				users: Array.from(n.nsp.sockets.values()).map(s => s.data.user.name ?? '')
			}))

			// send the capacity and sessions
			const capacity = docker.getCapacity()
			server.emit('sessions', { capacity, sessions })
		}
	})

	robots.on('leave', (robot) => {
		// delete the namespace if it exists
		const namespace = namespaces.get(robot.info.name)
		if (namespace) {
			logger.info('Removing namespace', { robot: robot.info })
			namespace.nsp.disconnectSockets()
			namespace.nsp.removeAllListeners()
			namespace.dispose()
			namespaces.delete(robot.info.name)
			server._nsps.delete(`/${robot.info.name}`)
		}

		// send the new robot list if the robot is virtual
		if (robot.virtual) {
			// filter the namespaces for virtual robots
			const sessions: RobotSession[] = Array.from(namespaces.values()).filter(n => n.robot.virtual).map(n => ({
				...publicRobotInfo(n.robot.info),
				type: n.robot.virtual ?? 'sandbox',
				users: Array.from(n.nsp.sockets.values()).map(s => s.data.user.name ?? '')
			}))

			// send the capacity and sessions
			const capacity = docker.getCapacity()
			server.emit('sessions', { capacity, sessions })
		}
	})

	// handle connection events
	server.on('connection', (socket) => {
		logger.http(`Socket ${socket.id} connected`, { user: socket.data.user })

		// filter the namespaces for virtual robots
		const sessions: RobotSession[] = Array.from(namespaces.values()).filter(n => n.robot.virtual).map(n => ({
			...publicRobotInfo(n.robot.info),
			type: n.robot.virtual ?? 'sandbox',
			users: Array.from(n.nsp.sockets.values()).map(s => `${s.data.user.name} (${s.data.type})` ?? '')
		}))

		// send the capacity and sessions
		const capacity = docker.getCapacity()
		server.emit('sessions', { capacity, sessions })

		/** The user's approved sessions that have started by `until` and have not ended yet */
		const approvedRequests = (until: Date = new Date()) => prisma.robotSessionRequest.findMany({
			where: {
				userId: socket.data.user.id,
				session: {
					start: { lte: until.toISOString() },
					end: { gte: new Date().toISOString() },
				},
				status: { in: ['ACCEPTED'] },
			},
			include: { session: { include: { robot: true } } },
			orderBy: { session: { start: 'asc' } },
		})

		/** The real robot the user may join now: the named one, or the only one with an approved session running now */
		const chooseApprovedRobot = async (robotName: string | null): Promise<{ robot: RobotConnection } | { error: string }> => {
			const chosen = chooseRealSession(await approvedRequests(), robotName)
			if ('error' in chosen) return chosen
			const robot = robots.connections.get(chosen.request.session.robot.name)
			if (!robot) return { error: 'Robot not found' }
			if (!robot.active) return { error: 'Found a scheduled session for the user, but the robot is not yet available' }
			return { robot }
		}

		// join robot session
		socket.on('join', async (name, callback) => {
			if (typeof callback !== 'function') return

			// get the robot
			const robot = robots.connections.get(name)
			if (!robot) return callback(false, 'Robot not found')

			// a real robot needs the same approved session as 'real'
			if (!robot.virtual) {
				const chosen = await chooseApprovedRobot(name)
				if ('error' in chosen) {
					logger.info('Join of a real robot denied', { user: socket.data.user, robot: name, reason: chosen.error })
					return callback(false, chosen.error)
				}
			}

			// generate the access token
			const token = await generateAccessToken(socket.data.user, robot.info)
			socket.data.namespace = robot.info
			callback(true, { robot: publicRobotInfo(robot.info), token })
		})

		// spawn a virtual robot: a URSim container, or a simulated FR3 container
		const spawnVirtual = async (type: SessionType, model: 'ur' | 'franka', callback: CallbackFn<JoinSessionOut>) => {
			logger.info('Virtual robot requested', { user: socket.data.user, model })

			// try to spawn a virtual robot
			const robot = await docker.requestVirtualRobot(model)

			// connect to the virtual robot
			const info = await robots.connectVirtualRobot(robot, type)

			// generate the access token
			const token = await generateAccessToken(socket.data.user, info)
			socket.data.namespace = info

			// wait for the robot to be ready (an FR3 container that never comes up is closed again)
			const ready = await new Promise<boolean>((resolve) => {
				const timeout = model === 'franka' ? setTimeout(() => { robots.off('join', listen); resolve(false) }, VIRTUAL_FRANKA_START_MS) : undefined
				const listen = (connection: RobotConnection) => {
					if (connection.info.name === info.name) {
						robots.off('join', listen)
						clearTimeout(timeout)

						// wait for an additional second to be sure
						setTimeout(() => resolve(true), 1000)
					}
				}
				robots.on('join', listen)
			})
			if (!ready) {
				logger.error('Virtual robot did not start', { robot: info.name, model })
				robots.closeVirtualDriver(info.name)
				await docker.closeVirtualRobot(info.name).catch(e => logger.error('Could not close the virtual robot', { error: e }))
				return callback(false, 'The virtual robot did not start. Please try again.')
			}

			callback(true, { robot: publicRobotInfo(info), token })
		}

		socket.on('virtual', (type, callback) => {
			spawnVirtual(type, 'ur', callback).catch(e => {
				logger.error('Could not start a virtual robot', { error: e, user: socket.data.user })
				if (typeof callback === 'function') callback(false, 'Could not start a virtual robot.')
			})
		})

		socket.on('virtual:robot', (payload, callback) => {
			if (typeof callback !== 'function') return
			const parsed = VirtualRobot.safeParse(payload)
			if (!parsed.success) return callback(false, 'virtual:robot needs { type: "exercises" | "sandbox", model: "universal_robots_ur" | "franka_research_3" }')
			spawnVirtual(parsed.data.type, parsed.data.model === 'franka_research_3' ? 'franka' : 'ur', callback)
				.catch(e => {
					logger.error('Could not start a virtual robot', { error: e, user: socket.data.user })
					callback(false, 'Could not start a virtual robot.')
				})
		})

		// join real robot
		socket.on('real', async (robotOrCallback, maybeCallback) => {
			// 'real' (callback) as before, or 'real' (robot name, callback)
			const robotName = typeof robotOrCallback === 'string' ? robotOrCallback : null
			const callback = typeof robotOrCallback === 'function' ? robotOrCallback : maybeCallback
			if (typeof callback !== 'function') return
			logger.info('Real robot requested', { user: socket.data.user, robot: robotName })

			// the named robot, or the only one the user may use now
			const chosen = await chooseApprovedRobot(robotName)
			if ('error' in chosen) {
				logger.info('Real robot request denied', { user: socket.data.user, robot: robotName, reason: chosen.error })
				return callback(false, chosen.error)
			}
			const robot = chosen.robot

			// generate the access token
			const token = await generateAccessToken(socket.data.user, robot.info)
			logger.info('Real robot request approved', { user: socket.data.user, robot: robot.info.name })
			socket.data.namespace = robot.info
			callback(true, { robot: publicRobotInfo(robot.info), token })
		})

		// list the user's approved bookings of real robots, running now or starting soon
		socket.on('bookings', async (callback) => {
			if (typeof callback !== 'function') return
			try {
				const now = new Date()
				const requests = await approvedRequests(new Date(now.getTime() + BOOKING_LOOKAHEAD_MS))
				const configured = new Map(env.ROBOTS.map(r => [r.name, {
					type: r.type,
					available: !!robots.connections.get(r.name)?.active,
				}]))
				callback(true, { bookings: listBookings(requests, configured, now) })
			} catch (error) {
				logger.error('Could not list bookings', { user: socket.data.user, error })
				callback(false, 'Could not list bookings')
			}
		})

		// send joined namespace
		socket.on('namespace', async (callback) => {
			const found = Array.from(server.sockets.sockets.values()).find(s => s.data.user.id === socket.data.user.id && !!s.data.namespace)
			if (!found || !found.data.namespace) return callback(false, 'No namespace found for user')

			const token = await generateAccessToken(socket.data.user, found.data.namespace)
			callback(true, { robot: publicRobotInfo(found.data.namespace), token })
		})
	})

	return server
}

// init socket.io server
// eslint-disable-next-line @typescript-eslint/no-explicit-any
export const [io, namespaces]: [Server<ClientToServerEvents, ServerToClientEvents, InterServerEvents, SocketData>, Map<string, RobotNamespace>] = [global.io ?? init(), global.namespaces ?? new Map()]
export default io

global.io = io
global.namespaces = namespaces
