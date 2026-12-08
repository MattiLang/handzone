import { describe, it } from 'node:test'
import assert from 'node:assert/strict'
import { devLoginBlocker, devUserId, devUserIsAdmin, isDevUser } from '../dev-login-policy'
import type { DevLoginState } from '../dev-login-policy'

const allowed: DevLoginState = { enabled: true, nodeEnv: 'development', configuredTypes: ['franka'], sessionKinds: ['simulated'] }

describe('development login policy', () => {
	it('allows a development server with only simulated robots', () => {
		assert.equal(devLoginBlocker(allowed), null)
		assert.equal(devLoginBlocker({ ...allowed, configuredTypes: [], sessionKinds: [] }), null)
	})

	it('is off unless enabled', () => {
		assert.match(devLoginBlocker({ ...allowed, enabled: false })!, /disabled/)
	})

	it('is refused in production', () => {
		assert.match(devLoginBlocker({ ...allowed, nodeEnv: 'production' })!, /production/)
	})

	it('is refused when a physical UR controller is configured', () => {
		assert.match(devLoginBlocker({ ...allowed, configuredTypes: ['franka', 'ur'] })!, /physical UR/)
	})

	it('is refused when a connected robot is physical or of unknown kind', () => {
		assert.match(devLoginBlocker({ ...allowed, sessionKinds: ['simulated', 'physical'] })!, /physical robot/)
		assert.match(devLoginBlocker({ ...allowed, sessionKinds: [undefined] })!, /physical robot/)
	})

	it('is refused while robot connections cannot be checked', () => {
		assert.match(devLoginBlocker({ ...allowed, sessionKinds: null })!, /cannot be checked/)
	})

	it('derives user ids from names', () => {
		assert.equal(devUserId('  Matti Lang '), 'dev:matti-lang')
		assert.equal(devUserId('***'), null)
		assert.ok(isDevUser(devUserId('Alice')))
		assert.ok(!isDevUser('surfconext-subject-id'))
	})
})

describe('development login with a physical robot (DEV_LOGIN_PHYSICAL)', () => {
	const physical: DevLoginState = {
		...allowed, sessionKinds: ['simulated', 'physical'],
		physicalOverride: { enabled: true, allowedAddresses: ['192.168.1.50'] },
	}

	it('allows only the listed client addresses', () => {
		assert.equal(devLoginBlocker(physical, '192.168.1.50'), null)
		assert.equal(devLoginBlocker(physical, '::ffff:192.168.1.50'), null)
		assert.match(devLoginBlocker(physical, '192.168.1.51')!, /not allowed/)
		assert.match(devLoginBlocker(physical)!, /not allowed/)
	})

	it('changes nothing when switched off, in production or with a UR configured', () => {
		const off = { ...physical, physicalOverride: { enabled: false, allowedAddresses: ['192.168.1.50'] } }
		assert.match(devLoginBlocker(off, '192.168.1.50')!, /physical robot is connected/)
		assert.match(devLoginBlocker({ ...physical, nodeEnv: 'production' }, '192.168.1.50')!, /production/)
		assert.match(devLoginBlocker({ ...physical, configuredTypes: ['ur'] }, '192.168.1.50')!, /physical UR/)
	})

	it('leaves simulated sessions as they were, from any address', () => {
		assert.equal(devLoginBlocker({ ...physical, sessionKinds: ['simulated'] }, '10.0.0.9'), null)
	})

	it('makes only the listed names teachers while a physical robot is connected', () => {
		assert.equal(devUserIsAdmin('dev:matti', false, true, ['Matti']), true)
		assert.equal(devUserIsAdmin('dev:alice', true, true, ['Matti']), false)
		assert.equal(devUserIsAdmin('dev:alice', true, false, ['Matti']), true)
		assert.equal(devUserIsAdmin('dev:alice', false, false, []), false)
	})
})
