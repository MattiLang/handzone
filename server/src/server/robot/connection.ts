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
import { EventEmitter } from 'events'
import { createServer } from 'net'
import { Buffer } from 'buffer'
import { parseRealtimeData } from '@/server/socket/realtime'
import { VideoConnection } from './video'
import { Sema } from 'async-sema'
import { RobotControl } from '@/server/socket/control'
import { UrDriver } from './driver/ur'

// import types
import type { RobotEmitter } from './emitter'
import type { RobotDriver } from './driver/types'
import type { SessionType } from '@/types/Socket/Index'
import type { VNCProxy } from './vnc'
import type { Socket } from 'net'
import type { Logger } from 'winston'
import type env from '../environment'

export type RobotInfo = typeof env['ROBOTS'][number]

/** Callback instructions share the TCP server on port 4000: one at a time across all robots */
const callbackSemaphore = new Sema(1)

/** A robot of a session: commanded through its RobotDriver, plus cameras, pause and control rules */
export abstract class RobotConnection extends (EventEmitter as new () => RobotEmitter) {
	virtual: SessionType | null
	video?: Set<VideoConnection>
	info: RobotInfo
	logger: Logger
	active: boolean = false
	paused: boolean = false
	/** Who may command this robot; see RobotControl */
	control: RobotControl
	/** Robot-agnostic commands and state */
	abstract readonly driver: RobotDriver

	constructor(info: RobotInfo, virtual: SessionType | null, logger: Logger) {
		// initialize the EventEmitter
		super()

		// initialize the class variables
		this.virtual = virtual
		this.video = new Set()
		this.info = info
		this.logger = logger
		this.control = new RobotControl(this, (message, meta) => logger.warn(message, meta))

		// initialize the video connection if the robot has a camera
		info.camera.forEach(camera => {
			this.video?.add(new VideoConnection(camera, logger))
		})
	}

	/** Brings the robot to a controlled stop. A controlled stop, not an emergency stop. */
	async stop() {
		await this.driver.stop()
	}

	/** Releases resources when the robot leaves */
	clear() { }
}

/** A Universal Robots controller, commanded with URScript over a TCP socket */
export class UrConnection extends RobotConnection {
	/** The TCP socket for reading data */
	socket: Socket
	vnc?: VNCProxy
	interval?: NodeJS.Timeout
	realtimeBuffer?: Buffer
	readonly driver: UrDriver

	constructor(robot: Socket, info: RobotInfo, virtual: SessionType | null, logger: Logger) {
		super(info, virtual, logger)
		this.socket = robot
		this.driver = new UrDriver(this)

		// start the interval at 25hz which should be enough for most applications
		this.interval = setInterval(() => this.handleRealtimeData(), 40)

		// handle incoming messages
		this.socket.on('data', (data) => {
			// check if the data is realtime data
			const header = this.getRealtimeHeader(data)

			// check if the buffer length is the length of the realtime buffer
			if (header) {
				this.realtimeBuffer = data
			} else {
				// emit the message
				this.emit('response', data)
			}
		})

	}

	clear() {
		clearTimeout(this.interval)
		this.driver.close()
	}

	async handleRealtimeData() {
		// get the latest buffer
		const data = this.realtimeBuffer
		if (!data) return

		// emit the raw realtime data
		this.emit('realtime:raw', data)

		// parse the realtime data
		const parsed = await parseRealtimeData(data)
		this.emit('realtime:parsed', parsed)
	}

	getRealtimeHeader(data: Buffer) {
		// verify the size of the package, realtime data has a fixed size of 1220 bytes, if so, return true
		return data.length % 1220 === 0
	}

	/** Sends an instruction to the robot */
	async send(instruction: string) {
		this.logger.http(`Sending instruction: ${instruction}`, { instruction })

		// send the instruction as a utf-8 buffer
		this.socket.write(Buffer.from(instruction, 'utf-8'))
	}


	/** sends an instruction with a callback */
	async sendCallback(instruction: string) {
		this.logger.http(`Sending instruction with callback: ${instruction}`, { instruction })

		// acquire a semaphore
		await callbackSemaphore.acquire()

		const promise = new Promise<Buffer>((resolve, reject) => {
			// set timeout to 5 seconds
			let timeout = setTimeout(() => {
				server.close()
				server.on('close', () => { callbackSemaphore.release() })

				reject(new Error('Timeout'))
			}, 5000)

			// create a tcp server receive values from the robot and listen on port 4000
			const server = createServer(socket => {

				// update timeout
				clearTimeout(timeout)
				timeout = setTimeout(() => {
					server.close()
					server.on('close', () => { callbackSemaphore.release() })

					reject(new Error('Timeout'))
				}, 50)

				socket.once('data', data => {
					clearTimeout(timeout)
					server.close()
					server.on('close', () => { callbackSemaphore.release() })

					this.logger.http(`Received callback for instruction: ${instruction}`, { instruction, data })
					resolve(data)
				})

				socket.on('error', () => {
					this.logger.warn(`Received error for instruction: ${instruction}`, { instruction })
				})
			})
			server.maxConnections = 1
			server.listen(4000)
		})

		// send the instruction as a utf-8 buffer
		this.socket.write(Buffer.from(instruction, 'utf-8'))

		return promise
	}
}
/** A robot behind a driver service (drivers/franka), commanded through the HANDZONe driver protocol */
export class DriverConnection extends RobotConnection {
	constructor(readonly driver: RobotDriver, info: RobotInfo, virtual: SessionType | null, logger: Logger) {
		super(info, virtual, logger)
	}
}
