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
import { describe, it } from 'node:test'
import assert from 'node:assert/strict'
import { EventEmitter } from 'events'
import { UrDriver } from '../ur'
import { quaternionToRotvec, rotvecToQuaternion } from '../rotation'
import type { RealtimeDataOut } from '@/types/Socket/Realtime'

class FakeConnection extends EventEmitter {
	virtual = 'sandbox'
	sent: string[] = []
	async send(script: string) { this.sent.push(script) }
	/** Emits one realtime sample */
	sample(fields: Partial<RealtimeDataOut> = {}) {
		this.emit('realtime:parsed', {
			time: 1, program_state: 1, robot_mode: 7, safety_mode: 1,
			q_actual: [0, -1.57, 1.57, -1.57, -1.57, 0], qd_actual: Array(6).fill(0),
			tool_vector_actual: [0.4, 0.1, 0.3, 0, 3.14159, 0], ...fields,
		} as RealtimeDataOut)
	}
}

const setup = () => {
	const clock = { t: 0 }
	const connection = new FakeConnection()
	const driver = new UrDriver(connection, () => clock.t)
	connection.sample()
	return { clock, connection, driver }
}

describe('UrDriver', () => {
	it('describes a 6-axis robot without gripper, preview or recover', () => {
		const { driver } = setup()
		assert.equal(driver.description.dof, 6)
		assert.equal(driver.description.sessionKind, 'simulated')
		assert.ok(!driver.description.capabilities.includes('gripper'))
		assert.ok(!driver.description.capabilities.includes('preview'))
	})

	it('turns realtime data into state', () => {
		const { driver } = setup()
		assert.equal(driver.state?.mode, 'idle')
		assert.deepEqual(driver.state?.tcpPosition, [0.4, 0.1, 0.3])
		const [x, y, z, w] = driver.state!.tcpOrientation
		assert.ok(Math.abs(y - 1) < 1e-5 && Math.abs(x) + Math.abs(z) + Math.abs(w) < 1e-5)
	})

	it('scales moves with speed and formats poses as UR poses', async () => {
		const { connection, driver } = setup()
		driver.move({ kind: 'joints', q: [0, -1, 1, -1, -1, 0] }, { speed: 0.5 })
		assert.equal(connection.sent.at(-1), 'movej([0,-1,1,-1,-1,0],a=0.7,v=0.525)\n')
		driver.move({ kind: 'linear', position: [0.4, 0.1, 0.2], orientation: [0, 1, 0, 0] }, { speed: 1 })
		assert.match(connection.sent.at(-1)!, /^movel\(p\[0\.4,0\.1,0\.2,0,3\.141593,0\],a=1\.2,v=0\.25\)\n$/)
		driver.move({ kind: 'pose', position: [0.4, 0.1, 0.2], orientation: [0, 1, 0, 0] })
		assert.match(connection.sent.at(-1)!, /^movej\(p\[/)
		driver.move({ kind: 'joint_path', waypoints: [[0, 0, 0, 0, 0, 0], [0.1, 0, 0, 0, 0, 0]] })
		assert.equal(connection.sent.at(-1), 'def handzone_path():\n  movej([0,0,0,0,0,0],a=0.7,v=0.525)\n  movej([0.1,0,0,0,0,0],a=0.7,v=0.525)\nend\n')
	})

	it('follows a move through the program state', async () => {
		const { connection, driver } = setup()
		const handle = driver.move({ kind: 'joints', q: [0, -1, 1, -1, -1, 0] })
		assert.equal((await handle.accepted).status, 'accepted')
		connection.sample({ program_state: 2 })
		assert.equal(driver.state?.mode, 'moving')
		connection.sample({ program_state: 1 })
		connection.sample({ program_state: 1 })
		assert.deepEqual(await handle.done, { status: 'succeeded' })
		assert.equal(driver.state?.mode, 'idle')
	})

	it('reports a motion the controller does not start', async () => {
		const { clock, connection, driver } = setup()
		const handle = driver.move({ kind: 'joints', q: [0, -1, 1, -1, -1, 0] })
		clock.t = 2000
		connection.sample()
		assert.equal((await handle.done).code, 'not_started')
	})

	it('aborts on a protective stop and refuses commands while in error', async () => {
		const { connection, driver } = setup()
		const handle = driver.move({ kind: 'joints', q: [0, -1, 1, -1, -1, 0] })
		connection.sample({ program_state: 2 })
		connection.sample({ safety_mode: 3 })
		assert.deepEqual(await handle.done, { status: 'aborted', code: 'robot_error', message: 'Protective stop' })
		const next = await driver.move({ kind: 'joints', q: [0, -1, 1, -1, -1, 0] }).done
		assert.equal(next.code, 'robot_error')
	})

	it('preempts the running command and stops on request', async () => {
		const { connection, driver } = setup()
		const first = driver.move({ kind: 'joints', q: [0, -1, 1, -1, -1, 0] })
		const second = driver.move({ kind: 'joints', q: [0.1, -1, 1, -1, -1, 0] })
		assert.equal((await first.done).status, 'preempted')
		await driver.stop()
		assert.equal((await second.done).code, 'stopped')
		assert.equal(connection.sent.at(-1), 'stopj(2)\n')
	})

	it('jogs with a time-to-live, keeps going while refreshed and caps speeds', async () => {
		const { clock, connection, driver } = setup()
		const handle = driver.jog({ mode: 'cartesian', velocity: [1, 0, 0, 0, 0, 0], ttlMs: 2000 }, 'j1')
		assert.equal(connection.sent.at(-1), 'speedl([0.25,0,0,0,0,0],a=1,t=0.5)\n')
		connection.sample({ program_state: 2 })
		clock.t = 400
		assert.equal(driver.jog({ mode: 'cartesian', velocity: [1, 0, 0, 0, 0, 0] }, 'j1'), handle)
		connection.sample({ program_state: 1 })
		connection.sample({ program_state: 1 })
		assert.equal(driver.state?.mode, 'jogging')
		clock.t = 700
		connection.sample({ program_state: 1 })
		assert.deepEqual(await handle.done, { status: 'succeeded', code: 'expired' })
	})

	it('rejects malformed values instead of writing them into URScript', async () => {
		const { connection, driver } = setup()
		const count = connection.sent.length
		assert.equal((await driver.move({ kind: 'joints', q: [0, 0, 0, 0, 0, Number.NaN] }).done).code, 'invalid_request')
		assert.equal((await driver.move({ kind: 'joints', q: [0, 0, 0] }).done).code, 'invalid_request')
		assert.equal((await driver.move({ kind: 'linear', position: [0, 0, 0], orientation: [0, 0, 0, 0] }).done).code, 'invalid_request')
		assert.equal((await driver.move({ kind: 'joints', q: Array(6).fill(0) }, { speed: 2 }).done).code, 'invalid_request')
		assert.equal(connection.sent.length, count)
	})

	it('reports what it does not support', async () => {
		const { driver } = setup()
		assert.equal((await driver.gripper({ action: 'open' }).done).code, 'not_supported')
		assert.equal((await driver.recover().done).code, 'not_supported')
		assert.equal((await driver.preview()).code, 'not_supported')
	})
})

describe('rotation', () => {
	it('round-trips rotation vectors through quaternions', () => {
		for (const r of [[0, 0, 0], [0.1, -0.2, 0.3], [0, 3.1, 0], [-1.2, 0.4, 2.0]]) {
			const back = quaternionToRotvec(rotvecToQuaternion(r))
			r.forEach((v, i) => assert.ok(Math.abs(v - back[i]!) < 1e-9, `${r} -> ${back}`))
		}
	})
})
