import { describe, it } from 'node:test'
import assert from 'node:assert/strict'
import { robotModel, publicRobotInfo, listBookings, BOOKING_LOOKAHEAD_MS } from '../robot-info'

describe('robot information sent to clients', () => {
	it('maps the configured type to the model of RobotDescription', () => {
		assert.equal(robotModel('franka'), 'franka_research_3')
		assert.equal(robotModel('ur'), 'universal_robots_ur')
	})

	it('sends name, address and model, and keeps the driver, ports and cameras on the server', () => {
		const info = {
			name: 'fr3-lab', type: 'franka' as const, address: 'localhost', port: 30003, vnc: 5900,
			driver: 'ws://127.0.0.1:8767', camera: [{ name: 'top', address: 'rtsp://10.0.0.5/stream' }],
		}
		assert.deepEqual(publicRobotInfo(info), { name: 'fr3-lab', address: 'localhost', model: 'franka_research_3' })
	})
})

describe('listing bookings', () => {
	const now = new Date('2026-12-10T14:00:00Z')
	const at = (minutes: number) => new Date(now.getTime() + minutes * 60_000)
	const request = (robot: string, start: number, end: number) => ({ session: { start: at(start), end: at(end), robot: { name: robot } } })
	const robots = new Map([
		['fr3-lab', { type: 'franka' as const, available: true }],
		['fr3-rehearsal', { type: 'franka' as const, available: false }],
		['robot-1', { type: 'ur' as const, available: true }],
	])

	it('lists running sessions with model and availability', () => {
		assert.deepEqual(listBookings([request('fr3-lab', -30, 60), request('fr3-rehearsal', -10, 50)], robots, now), [
			{ robot: 'fr3-lab', model: 'franka_research_3', available: true, start: at(-30).toISOString(), end: at(60).toISOString() },
			{ robot: 'fr3-rehearsal', model: 'franka_research_3', available: false, start: at(-10).toISOString(), end: at(50).toISOString() },
		])
	})

	it('lists a session starting within the lookahead as not yet available, and leaves out later and ended ones', () => {
		const soon = BOOKING_LOOKAHEAD_MS / 60_000 - 1
		const result = listBookings([request('robot-1', soon, 90), request('robot-1', soon + 5, 90), request('fr3-lab', -60, -1)], robots, now)
		assert.deepEqual(result.map(b => [b.robot, b.model, b.available]), [['robot-1', 'universal_robots_ur', false]])
	})

	it('leaves the model out for a robot that is not configured', () => {
		const [booking] = listBookings([request('old-robot', -5, 5)], robots, now)
		assert.deepEqual(booking, { robot: 'old-robot', available: false, start: at(-5).toISOString(), end: at(5).toISOString() })
	})
})
