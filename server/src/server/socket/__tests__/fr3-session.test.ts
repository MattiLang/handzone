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
 * End to end: VR-like clients in an FR3 session, through the real namespace
 * wiring, ProtocolDriver and the FR3 driver (drivers/franka) with its simulator.
 *
 * Opt-in, as it needs the driver running:
 *   (drivers/franka) uv run handzone-franka --config config/simulation.toml
 *   (server)         FR3_DRIVER_URL=ws://127.0.0.1:8765 npm test
 */

import { after, before, describe, it } from 'node:test'
import assert from 'node:assert/strict'
import { mkdtempSync } from 'fs'
import { tmpdir } from 'os'
import { join as joinPath } from 'path'
import { createServer } from 'http'
import { Server } from 'socket.io'
import { io as connectClient, type Socket as ClientSocket } from 'socket.io-client'
import type { AddressInfo } from 'net'
import type { RobotResultOut, RobotStateOut, RobotDescriptionOut } from '@/types/Socket/Robot'

const DRIVER_URL = process.env.FR3_DRIVER_URL
const READY = [0, -Math.PI / 4, 0, -3 * Math.PI / 4, 0, Math.PI / 2, Math.PI / 4]
const ROBOT = { name: 'fr3-test', type: 'franka' as const, port: 0, address: 'localhost', driver: DRIVER_URL, camera: [] }

type Ack = [boolean, RobotResultOut | string]

class Participant {
	socket: ClientSocket
	description: RobotDescriptionOut | null = null
	state: RobotStateOut | null = null
	results: RobotResultOut[] = []
	pendantOwner: string | null = null

	constructor(url: string, token: string) {
		this.socket = connectClient(url, { auth: { token, type: 'vr' }, transports: ['websocket'], reconnection: false })
		this.socket.on('robot:description', d => { this.description = d })
		this.socket.on('robot:state', s => { this.state = s })
		this.socket.on('robot:result', r => { this.results.push(r) })
		this.socket.on('unity:pendant', ({ owner }) => { this.pendantOwner = owner })
	}

	request(event: string, ...payload: unknown[]): Promise<Ack> {
		return new Promise(resolve => this.socket.emit(event, ...payload, (ok: boolean, data: RobotResultOut | string) => resolve([ok, data])))
	}

	async final(id: string, timeout = 30_000): Promise<RobotResultOut> {
		await until(() => this.results.some(r => r.id === id), timeout)
		return this.results.find(r => r.id === id)!
	}

	async move(target: object, speed = 1): Promise<RobotResultOut> {
		const [ok, ack] = await this.request('robot:move', { target, speed })
		assert.ok(ok, String(ack))
		const result = ack as RobotResultOut
		return result.status === 'accepted' ? this.final(result.id) : result
	}
}

const until = async (predicate: () => boolean, timeout = 10_000) => {
	const end = Date.now() + timeout
	while (!predicate()) {
		if (Date.now() > end) throw new Error('timed out')
		await new Promise(resolve => setTimeout(resolve, 20))
	}
}

describe('FR3 session end to end', { skip: !DRIVER_URL && 'set FR3_DRIVER_URL to run against the FR3 driver' }, () => {
	let io: Server
	let url: string
	let dispose: () => void
	let close: () => void
	let token: (id: string, admin?: boolean) => Promise<string>
	const participants: Participant[] = []
	const join = async (id: string) => {
		const p = new Participant(url, await token(id))
		participants.push(p)
		await until(() => p.socket.connected && p.description !== null && p.state !== null)
		return p
	}

	before(async () => {
		// the server modules read their configuration on import
		Object.assign(process.env, {
			URL: 'http://localhost', DOCKER_NETWORK: 'none', DATABASE_URL: 'postgresql://unused@localhost/unused',
			OAUTH_CLIENT_ID: 'unused', OAUTH_CLIENT_SECRET: 'unused', LOGS_PATH: mkdtempSync(joinPath(tmpdir(), 'handzone-logs-')),
		})
		const { initNamespace } = await import('../namespace')
		const { ProtocolDriver } = await import('@/server/robot/driver/protocol')
		const { DriverConnection } = await import('@/server/robot/connection')
		const { generateAccessToken } = await import('@/server/db/jwt')
		const { createLogger } = await import('winston')
		const logger = createLogger({ silent: true })

		await until(() => Boolean(global.jwtSecret))
		token = (id, admin = false) => generateAccessToken({ id, name: id, email: `${id}@example.org`, admin } as never, ROBOT)

		const driver = new ProtocolDriver(DRIVER_URL!, logger)
		await until(() => driver.connected && driver.state !== null)
		if (driver.description!.sessionKind !== 'simulated') {
			driver.close()
			throw new Error('Refusing to run: this test moves the robot, and the driver controls a physical robot')
		}
		const robot = new DriverConnection(driver, ROBOT, null, logger)

		const http = createServer()
		io = new Server(http)
		const namespace = initNamespace(io.of(`/${ROBOT.name}`) as never, robot, logger)
		dispose = namespace.dispose
		await new Promise<void>(resolve => http.listen(0, '127.0.0.1', resolve))
		url = `http://127.0.0.1:${(http.address() as AddressInfo).port}/${ROBOT.name}`
		close = () => { driver.close(); http.close() }
	})

	after(() => {
		participants.forEach(p => p.socket.disconnect())
		dispose?.()
		io?.close()
		close?.()
	})

	it('refuses a token issued for another robot session', async () => {
		const { generateAccessToken } = await import('@/server/db/jwt')
		const other = await generateAccessToken({ id: 'eve', name: 'eve' } as never, { ...ROBOT, name: 'other-robot' })
		const socket = connectClient(url, { auth: { token: other }, transports: ['websocket'], reconnection: false })
		const error = await new Promise<Error>(resolve => socket.on('connect_error', resolve))
		assert.match(error.message, /not authenticated/)
		socket.disconnect()
	})

	it('describes the FR3 and streams its state', async () => {
		const alice = await join('alice')
		assert.equal(alice.description!.model, 'franka_research_3')
		assert.equal(alice.description!.dof, 7)
		assert.ok(alice.description!.capabilities.includes('move.linear'))
		assert.equal(alice.state!.q.length, 7)
	})

	it('moves, previews and reports rejections', async () => {
		const alice = await join('alice')
		assert.equal((await alice.move({ kind: 'joints', q: READY })).status, 'succeeded')
		const [ok, preview] = await alice.request('robot:preview', { target: { kind: 'linear', position: [0.3, 0, 0.35], orientation: [1, 0, 0, 0] } })
		assert.ok(ok)
		assert.equal((preview as RobotResultOut).status, 'succeeded')
		const below = await alice.move({ kind: 'linear', position: [0.3, 0, -0.05], orientation: [1, 0, 0, 0] })
		assert.deepEqual([below.status, below.code], ['rejected', 'workspace'])
		const [valid, message] = await alice.request('robot:move', { target: { kind: 'joints', q: [0, 'x'] } })
		assert.equal(valid, false)
		assert.match(String(message), /target/)
	})

	it('previews and runs a pose path', async () => {
		const alice = await join('alice')
		assert.ok(alice.description!.capabilities.includes('move.pose_path'))
		assert.equal((await alice.move({ kind: 'joints', q: READY })).status, 'succeeded')
		const poses = [
			{ position: [0.4, 0, 0.45], orientation: [1, 0, 0, 0] },
			{ position: [0.4, 0.1, 0.45], orientation: [1, 0, 0, 0], linear: true },
			{ position: [0.35, 0.1, 0.35], orientation: [1, 0, 0, 0] },
		]
		const [ok, preview] = await alice.request('robot:preview', { target: { kind: 'pose_path', poses } })
		assert.ok(ok)
		const result = preview as RobotResultOut
		assert.equal(result.status, 'succeeded')
		assert.equal(result.poseQ!.length, 3)
		assert.deepEqual(result.poseQ![2], result.qGoal)
		assert.equal((await alice.move({ kind: 'pose_path', poses })).status, 'succeeded')
		const [valid, message] = await alice.request('robot:move', { target: { kind: 'pose_path', poses: [{ ...poses[1], elbow: 0.2 }] } })
		assert.equal(valid, false)
		assert.match(String(message), /elbow/)
	})

	it('lets only the pendant owner command, and everyone stop', async () => {
		const alice = await join('alice')
		const bob = await join('bob')
		alice.socket.emit('unity:pendant')
		await until(() => bob.pendantOwner === alice.socket.id)
		const [ok, reason] = await bob.request('robot:move', { target: { kind: 'joints', q: READY } })
		assert.deepEqual([ok, reason], [false, 'Another participant has control of the robot'])

		const [accepted, ack] = await alice.request('robot:move', { target: { kind: 'joints', q: [0.6, ...READY.slice(1)] }, speed: 0.2 })
		assert.ok(accepted)
		await until(() => bob.state!.mode === 'moving')
		const [stopped] = await new Promise<[boolean]>(resolve => bob.socket.emit('robot:stop', (s: boolean) => resolve([s])))
		assert.ok(stopped)
		const result = await alice.final((ack as RobotResultOut).id)
		assert.deepEqual([result.status, result.code], ['aborted', 'stopped'])
		alice.socket.disconnect()
		await until(() => bob.pendantOwner === '')
	})

	it('jogs while refreshed', async () => {
		const carol = await join('carol')
		await until(() => carol.state!.mode === 'idle', 5000)
		assert.equal((await carol.move({ kind: 'joints', q: READY })).status, 'succeeded')
		const y0 = carol.state!.tcpPosition[1]!
		for (let i = 0; i < 16; i++) {
			carol.socket.emit('robot:jog', { id: 'hold', mode: 'cartesian', velocity: [0, 0.1, 0, 0, 0, 0], ttlMs: 150 })
			await new Promise(resolve => setTimeout(resolve, 50))
		}
		const result = await carol.final('hold')
		assert.deepEqual([result.command, result.status, result.code], ['jog', 'succeeded', 'expired'])
		assert.ok(carol.state!.tcpPosition[1]! - y0 > 0.05, `moved ${carol.state!.tcpPosition[1]! - y0} m`)
	})

	it('never restarts a held jog after a stop, however long the refreshes continue', async () => {
		const frank = await join('frank')
		const grace = await join('grace')
		await until(() => frank.state!.mode === 'idle', 5000)
		assert.equal((await frank.move({ kind: 'joints', q: READY })).status, 'succeeded')
		const refresh = () => frank.socket.emit('robot:jog', { id: 'held', mode: 'joint', velocity: [0.3, 0, 0, 0, 0, 0, 0], ttlMs: 200 })
		for (let i = 0; i < 10; i++) { refresh(); await new Promise(resolve => setTimeout(resolve, 50)) }
		assert.equal(frank.state!.mode, 'jogging')
		// someone else presses stop; the holder's pendant keeps refreshing for another 1.5 s
		const stopped = new Promise<boolean>(resolve => grace.socket.emit('robot:stop', (s: boolean) => resolve(s)))
		for (let i = 0; i < 30; i++) { refresh(); await new Promise(resolve => setTimeout(resolve, 50)) }
		assert.ok(await stopped)
		const q1 = frank.state!.q[0]!
		await new Promise(resolve => setTimeout(resolve, 500))
		assert.ok(Math.abs(frank.state!.q[0]! - q1) < 0.005, `J1 moved ${frank.state!.q[0]! - q1} rad after the stop`)
		assert.equal(frank.state!.mode, 'idle')
		const results = frank.results.filter(r => r.id === 'held')
		assert.deepEqual(results.map(r => [r.status, r.code]), [['aborted', 'stopped']])
	})

	it('stops the robot when the controlling participant disconnects', async () => {
		const dave = await join('dave')
		const watcher = await join('erin')
		const [ok] = await dave.request('robot:move', { target: { kind: 'joints', q: [-0.6, ...READY.slice(1)] }, speed: 0.2 })
		assert.ok(ok)
		await until(() => watcher.state!.mode === 'moving')
		dave.socket.disconnect()
		await until(() => watcher.state!.mode === 'idle', 3000)
		const q0 = watcher.state!.q[0]!
		assert.ok(q0 > -0.55, `the arm continued to ${q0} rad`)
	})

	it('reserves clearing errors on a physical robot for teachers', async () => {
		const frank = await join('frank')
		const [ok, result] = await frank.request('robot:recover')
		// the simulator allows anyone; on a physical robot only admins (teachers)
		if (frank.description!.sessionKind === 'simulated' && !frank.description!.rehearsal) assert.ok(ok, String(result))
		else assert.deepEqual([ok, result], [false, 'Only a teacher can clear errors on the physical robot.'])
	})
})
