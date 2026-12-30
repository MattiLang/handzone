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

// run with: npm test
import { after, before, describe, it } from 'node:test'
import assert from 'node:assert/strict'
import { WebSocketServer, type WebSocket } from 'ws'
import { ProtocolDriver } from '../protocol'
import type { AddressInfo } from 'net'

const silent = { info: () => {}, warn: () => {}, error: () => {} }

const description = (epoch: number, version = '0.1') => ({
	type: 'description', protocol_version: version, model: 'franka_research_3', session_kind: 'simulated', dof: 7,
	joint_names: ['j1', 'j2', 'j3', 'j4', 'j5', 'j6', 'j7'], base_frame: 'fr3_link0', tcp_frame: 'fr3_hand_tcp',
	limits: { q_min: Array(7).fill(-1), q_max: Array(7).fill(1), dq_max: Array(7).fill(2) },
	max_dynamics_factor: 0.5, gripper_max_width: 0.08, capabilities: ['move.joints', 'gripper'], epoch,
})
const state = (epoch: number) => ({
	type: 'state', seq: 1, time: 1, epoch, mode: 'idle', q: Array(7).fill(0), dq: Array(7).fill(0),
	tcp_position: [0.3, 0, 0.5], tcp_orientation: [1, 0, 0, 0], elbow: 0, gripper_width: 0.08,
	gripper_grasped: false, active_command: null, error: null,
})

/** A scripted stand-in for the driver service: records messages, answers via `reply`. */
class FakeDriver {
	server!: WebSocketServer
	client: WebSocket | null = null
	// eslint-disable-next-line @typescript-eslint/no-explicit-any -- free-form messages in a test double
	received: Record<string, any>[] = []
	// eslint-disable-next-line @typescript-eslint/no-explicit-any
	reply: (msg: Record<string, any>, send: (m: object) => void) => void = () => {}
	epoch = 3
	version = '0.1'

	async start() {
		this.server = new WebSocketServer({ host: '127.0.0.1', port: 0 })
		await new Promise(resolve => this.server.once('listening', resolve))
		this.server.on('connection', ws => {
			this.client = ws
			ws.send(JSON.stringify(description(this.epoch, this.version)))
			ws.send(JSON.stringify(state(this.epoch)))
			ws.on('message', data => {
				const msg = JSON.parse(data.toString())
				this.received.push(msg)
				this.reply(msg, m => ws.send(JSON.stringify(m)))
			})
		})
		return `ws://127.0.0.1:${(this.server.address() as AddressInfo).port}`
	}

	async stop() {
		for (const ws of this.server.clients) ws.terminate()
		await new Promise(resolve => this.server.close(resolve))
	}
}

const until = async (predicate: () => boolean, timeout = 2000) => {
	const end = Date.now() + timeout
	while (!predicate()) {
		if (Date.now() > end) throw new Error('timed out')
		await new Promise(resolve => setTimeout(resolve, 10))
	}
}

describe('ProtocolDriver', () => {
	const fake = new FakeDriver()
	let url: string
	before(async () => { url = await fake.start() })
	after(async () => { await fake.stop() })

	const connect = async () => {
		const driver = new ProtocolDriver(url, silent, { reconnectDelay: 50, stopTimeout: 300 })
		await until(() => driver.connected && driver.state !== null)
		return driver
	}

	it('reads the description and state into camelCase', async () => {
		const driver = await connect()
		assert.equal(driver.description?.model, 'franka_research_3')
		assert.deepEqual(driver.description?.limits.qMax, Array(7).fill(1))
		assert.equal(driver.description?.gripperMaxWidth, 0.08)
		assert.deepEqual(driver.state?.tcpPosition, [0.3, 0, 0.5])
		assert.equal(driver.epoch, 3)
		driver.close()
	})

	it('sends moves with the current epoch and settles accepted, then done', async () => {
		fake.reply = (msg, send) => {
			if (msg.type !== 'move') return
			send({ type: 'result', id: msg.id, status: 'accepted', q_goal: msg.target.q })
			setTimeout(() => send({ type: 'result', id: msg.id, status: 'succeeded' }), 20)
		}
		const driver = await connect()
		const handle = driver.move({ kind: 'joints', q: [0.1, 0, 0, -1, 0, 1, 0] }, { speed: 0.3 })
		const accepted = await handle.accepted
		assert.equal(accepted.status, 'accepted')
		assert.deepEqual(accepted.qGoal, [0.1, 0, 0, -1, 0, 1, 0])
		assert.equal((await handle.done).status, 'succeeded')
		const sent = fake.received.at(-1)!
		assert.equal(sent.epoch, 3)
		assert.equal(sent.speed, 0.3)
		assert.deepEqual(sent.target, { kind: 'joints', q: [0.1, 0, 0, -1, 0, 1, 0] })
		driver.close()
	})

	it('passes rejections through with their code and message', async () => {
		fake.reply = (msg, send) => send({ type: 'result', id: msg.id, status: 'rejected', code: 'joint_limits', message: 'joint 4 above range' })
		const driver = await connect()
		const handle = driver.move({ kind: 'pose', position: [0.3, 0, 0.5], orientation: [1, 0, 0, 0] })
		const result = await handle.done
		assert.deepEqual(result, { status: 'rejected', code: 'joint_limits', message: 'joint 4 above range' })
		assert.equal((await handle.accepted).status, 'rejected')
		assert.equal(fake.received.at(-1)!.target.elbow, null)
		driver.close()
	})

	it('refreshes a jog with the same id and returns the same handle', async () => {
		fake.reply = (msg, send) => {
			if (msg.type === 'jog' && fake.received.filter(m => m.id === msg.id).length === 1) {
				send({ type: 'result', id: msg.id, status: 'accepted' })
			}
		}
		const driver = await connect()
		const first = driver.jog({ mode: 'joint', velocity: [0, 0, 0, 0, 0, 0, 0.2], ttlMs: 100 }, 'jog-1')
		const again = driver.jog({ mode: 'joint', velocity: [0, 0, 0, 0, 0, 0, 0.2], ttlMs: 100 }, 'jog-1')
		assert.equal(first, again)
		await until(() => fake.received.filter(m => m.id === 'jog-1').length === 2)
		assert.ok(fake.received.filter(m => m.id === 'jog-1').every(m => m.ttl_ms === 100 && m.epoch === 3))
		fake.client!.send(JSON.stringify({ type: 'result', id: 'jog-1', status: 'succeeded', code: 'expired' }))
		assert.deepEqual(await first.done, { status: 'succeeded', code: 'expired' })
		driver.close()
	})

	it('keeps the epoch a jog started in for its refreshes', async () => {
		fake.reply = (msg, send) => {
			if (msg.type === 'jog' && fake.received.filter(m => m.id === msg.id).length === 1) send({ type: 'result', id: msg.id, status: 'accepted' })
		}
		const driver = await connect()
		const jog = { mode: 'joint' as const, velocity: [0.2, 0, 0, 0, 0, 0, 0], ttlMs: 100 }
		const handle = driver.jog(jog, 'jog-epoch')
		await until(() => fake.received.some(m => m.id === 'jog-epoch'))
		// a stop elsewhere bumps the epoch while the pendant still refreshes
		fake.client!.send(JSON.stringify(state(4)))
		await until(() => driver.epoch === 4)
		driver.jog(jog, 'jog-epoch')
		await until(() => fake.received.filter(m => m.id === 'jog-epoch').length === 2)
		assert.deepEqual(fake.received.filter(m => m.id === 'jog-epoch').map(m => m.epoch), [3, 3])
		fake.client!.send(JSON.stringify({ type: 'result', id: 'jog-epoch', status: 'aborted', code: 'stopped' }))
		assert.equal((await handle.done).status, 'aborted')
		driver.close()
	})

	it('sends stop without an epoch and waits for the confirmation', async () => {
		fake.reply = (msg, send) => { if (msg.type === 'stop') send({ type: 'result', id: msg.id, status: 'succeeded' }) }
		const driver = await connect()
		await driver.stop()
		const sent = fake.received.at(-1)!
		assert.equal(sent.type, 'stop')
		assert.equal('epoch' in sent, false)
		driver.close()
	})

	it('throws when a stop is not confirmed', async () => {
		fake.reply = () => {}
		const driver = await connect()
		await assert.rejects(driver.stop(), /did not confirm/)
		driver.close()
	})

	it('aborts commands in flight when the connection drops, then reconnects', async () => {
		fake.reply = (msg, send) => { if (msg.type === 'move') send({ type: 'result', id: msg.id, status: 'accepted' }) }
		const driver = await connect()
		const events: boolean[] = []
		driver.on('connection', connected => events.push(connected))
		const handle = driver.move({ kind: 'joints', q: Array(7).fill(0) })
		await handle.accepted
		fake.client!.terminate()
		const result = await handle.done
		assert.equal(result.status, 'aborted')
		assert.equal(result.code, 'driver_unavailable')
		assert.equal(driver.state?.mode, 'disconnected')
		await until(() => driver.connected)
		assert.deepEqual(events, [false, true])
		driver.close()
	})

	it('rejects commands while disconnected', async () => {
		const driver = new ProtocolDriver('ws://127.0.0.1:9', silent, { reconnectDelay: 10_000 })
		const result = await driver.move({ kind: 'joints', q: Array(7).fill(0) }).done
		assert.equal(result.code, 'driver_unavailable')
		driver.close()
	})

	it('refuses a driver that speaks another protocol version', async () => {
		fake.version = '9.9'
		const driver = new ProtocolDriver(url, silent, { reconnectDelay: 50 })
		await new Promise(resolve => setTimeout(resolve, 300))
		assert.equal(driver.connected, false)
		fake.version = '0.1'
		driver.close()
	})
})
