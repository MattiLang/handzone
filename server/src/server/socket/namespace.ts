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
import { handleInterfacesEvents } from './interfaces'
import { handleInternalsEvents } from './internals'
import { handleRealtimeEvents } from './realtime'
import { handleMotionEvents } from './motion'
import { handleGrasshopperEvents } from './grasshopper'
import { handleUnityEvents } from './unity'
import { broadcastRobot, handleRobotEvents } from './robot'
import { UrConnection } from '../robot/connection'
import { validateAccessToken, generateAccessToken } from '@/server/db/jwt'
import { currentDevLoginBlocker, isDevUser, withDevAdmin } from '@/server/db/dev-login'

// import types
import type { Namespace } from 'socket.io'
import type { NamespaceClientToServerEvents, NamespaceServerToClientEvents, InterServerEvents, NamespaceSocketData } from './interface'
import type { PlayerData } from '@/types/Socket/Unity'
import type { RobotConnection } from '../robot/connection'
import type { Logger } from 'winston'

/** Initialize a new namespace by handling all the required events */
export const initNamespace = (namespace: Namespace<NamespaceClientToServerEvents, NamespaceServerToClientEvents, InterServerEvents, NamespaceSocketData>, robot: RobotConnection, logger: Logger, hooks: {
	/** Called when the last participant of a virtual robot's session has left */
	onVirtualSessionEmpty?: () => void
} = {}) => {

	// set up the namespace middleware
	namespace.use((socket, next) => {
		// get the token
		const token = socket.handshake.auth.token as string

		// check if the pin is valid
		validateAccessToken(token).then(({ user, robot: tokenRobot }) => {
			// a token is issued for one robot session
			if (tokenRobot.name !== robot.info.name) throw new Error(`Access token is for robot ${tokenRobot.name}`)
			const devBlocker = isDevUser(user.id) ? currentDevLoginBlocker(socket.handshake.address) : null
			if (devBlocker) throw new Error(`Development login refused: ${devBlocker}`)

			// attach the user to the socket
			socket.data.user = withDevAdmin(user)
			socket.data.robot = robot
			socket.data.type = socket.handshake.auth.type as typeof socket.data.type
			socket.data.color = '#' + (Math.random() * 0xFFFFFF << 0).toString(16)

			return next()
		}).catch(e => {
			logger.warn('Could not authenticate user', { error: e })
			return next(new Error('User not authenticated'))
		})
	})

	// create a map to store player data
	const players = new Map<string, PlayerData>()

	// handle the connection to the namespace
	namespace.on('connection', socket => {
		logger.http(`Socket ${socket.id} connected`, { user: socket.data.user })

		// handle socket disconnection
		socket.on('disconnect', () => {
			// stop the robot if this socket was controlling it
			robot.control.disconnected(socket).then(ownerLeft => {
				if (ownerLeft) namespace.emit('unity:pendant', { owner: '' })
			}).catch(e => logger.error('Could not stop the robot after a disconnect', { error: (e as Error)?.message }))
		})

		// handle all the incoming events; URScript events only exist for UR robots
		const ur = robot instanceof UrConnection ? robot : null
		if (ur) {
			handleMotionEvents(socket, ur, robot.control, logger)
			handleRealtimeEvents(socket, ur)
			handleInterfacesEvents(socket, ur, robot.control, logger)
			handleInternalsEvents(socket, ur, robot.control, logger)
		}
		handleGrasshopperEvents(socket, ur, robot.control, logger)
		handleUnityEvents(socket, ur, robot.control, players, logger)
		handleRobotEvents(socket, robot, robot.control, logger)

		// forward video events
		robot.video?.forEach(video => {
			video.on('frame', (data) => {
				socket.emit('video', video.camera.name, data.toString('base64'))
			})
		})

		// forward events between sockets

		// handle the message event
		socket.on('message', (message) => {
			socket.broadcast.emit('message', message)
		})

		// send a new token
		socket.on('token', async (callback) => {
			generateAccessToken(socket.data.user, socket.data.robot.info)
				.then(token => callback(true, token))
				.catch(e => callback(false, e.message))
		})

		// remove player data on disconnect
		socket.on('disconnect', () => {
			players.delete(socket.id)

			// close the virtual robot connection if no users are connected
			if (robot.virtual && namespace.sockets.size <= 0) {
				hooks.onVirtualSessionEmpty?.()
			}
		})
	})

	// emit the positions data
	const playerTimer = setInterval(() => {
		namespace.emit('unity:players', { players: Array.from(players.values()) })
	}, 100)

	// send the robot's description and state to everyone in the session
	const stopBroadcast = broadcastRobot({
		description: payload => namespace.emit('robot:description', payload),
		state: payload => namespace.emit('robot:state', payload),
	}, robot)

	const dispose = () => {
		clearInterval(playerTimer)
		stopBroadcast()
	}

	logger.info('Namespace initialized')
	return { nsp: namespace, dispose }
}