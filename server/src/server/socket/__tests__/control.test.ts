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
import { RobotControl, findInvalidArgument, guard, type ControlSocket } from '../control'

const makeRobot = () => {
	const robot = { paused: false, stops: 0, async stop() { robot.stops++ } }
	return robot
}
const socket = (id: string, user: string): ControlSocket => ({ id, data: { user: { id: user } } })

const alice = socket('s1', 'alice')
const aliceGh = socket('s2', 'alice')
const bob = socket('s3', 'bob')

describe('RobotControl', () => {
	it('lets anyone command while nobody holds the pendant', () => {
		const control = new RobotControl(makeRobot())
		assert.equal(control.authorize(alice), null)
		assert.equal(control.authorize(bob), null)
	})

	it('limits commands to the pendant owner, on any of their connections', () => {
		const control = new RobotControl(makeRobot())
		assert.ok(control.takePendant(alice))
		assert.equal(control.authorize(alice), null)
		assert.equal(control.authorize(aliceGh), null)
		assert.match(control.authorize(bob) ?? '', /Another participant/)
	})

	it('refuses everything, including taking the pendant, while paused', () => {
		const robot = makeRobot()
		const control = new RobotControl(robot)
		robot.paused = true
		assert.match(control.authorize(alice) ?? '', /paused/)
		assert.equal(control.takePendant(alice), false)
		assert.equal(control.owner, null)
	})

	it('stops the robot and frees the pendant when the owner disconnects', async () => {
		const robot = makeRobot()
		const control = new RobotControl(robot)
		control.takePendant(alice)
		assert.equal(await control.disconnected(bob), false)
		assert.equal(robot.stops, 0)
		assert.equal(await control.disconnected(alice), true)
		assert.equal(robot.stops, 1)
		assert.equal(control.authorize(bob), null)
	})

	it('stops the robot when the last commander disconnects', async () => {
		const robot = makeRobot()
		const control = new RobotControl(robot)
		control.commanded(bob)
		await control.disconnected(alice)
		assert.equal(robot.stops, 0)
		await control.disconnected(bob)
		assert.equal(robot.stops, 1)
		await control.disconnected(bob)
		assert.equal(robot.stops, 1)
	})
})

describe('findInvalidArgument', () => {
	it('accepts numeric payloads and acknowledgement callbacks', () => {
		assert.equal(findInvalidArgument([{ q: [0, -1.57, 1.2e-3, 0, 0, 0], a: 1.4, v: '1.05', t: 0, r: null }]), null)
		assert.equal(findInvalidArgument([{ n: 0, b: true }, () => {}]), null)
		assert.equal(findInvalidArgument([[0.1, 0.2, 0.3, 0, 3.14, 0]]), null)
	})

	it('rejects anything that could inject a robot program', () => {
		assert.match(findInvalidArgument([{ q: [0, 0, 0, 0, 0, '0])\npowerdown()\n#'] }]) ?? '', /argument 0\.q\[5\]/)
		assert.match(findInvalidArgument([{ a: 'sec' }]) ?? '', /not a number/)
		assert.match(findInvalidArgument([{ a: Number.NaN }]) ?? '', /finite/)
		assert.match(findInvalidArgument([{ a: Infinity }]) ?? '', /finite/)
		assert.match(findInvalidArgument([{ a: new Date() }]) ?? '', /unsupported/)
		assert.match(findInvalidArgument([[[[[[[1]]]]]]]) ?? '', /nested/)
	})
})

describe('guard', () => {
	it('forwards allowed commands and records the commander', () => {
		const control = new RobotControl(makeRobot())
		const calls: unknown[][] = []
		guard(alice, control, (...args: unknown[]) => calls.push(args))({ a: 1 })
		assert.deepEqual(calls, [[{ a: 1 }]])
		assert.equal(control.lastCommander, alice.id)
	})

	it('drops rejected commands and answers the acknowledgement', () => {
		const control = new RobotControl(makeRobot())
		control.takePendant(alice)
		const rejections: string[] = []
		let forwarded = false
		let ack: unknown[] = []
		const handler = guard(bob, control, (..._args: unknown[]) => { forwarded = true }, { onReject: r => rejections.push(r) })
		handler({ a: 1 }, (...args: unknown[]) => { ack = args })
		assert.equal(forwarded, false)
		assert.deepEqual(ack, [false, 'Another participant has control of the robot'])
		assert.equal(rejections.length, 1)
		assert.equal(control.lastCommander, null)
	})

	it('lets anyone stop, also while paused, and skips argument checks only for programs', () => {
		const robot = makeRobot()
		const control = new RobotControl(robot)
		control.takePendant(alice)
		robot.paused = true
		let stopped = false
		guard(bob, control, () => { stopped = true }, { anyParticipant: true })()
		assert.ok(stopped)

		robot.paused = false
		let program = ''
		guard(alice, control, (p: string) => { program = p }, { authorizationOnly: true })('movej([0,0,0,0,0,0])')
		assert.equal(program, 'movej([0,0,0,0,0,0])')
		let rejected = false
		guard(alice, control, (_program: string) => {}, { onReject: () => { rejected = true } })('movej([0,0,0,0,0,0])')
		assert.ok(rejected)
	})
})
