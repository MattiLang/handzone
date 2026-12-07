import { describe, it } from 'node:test'
import assert from 'node:assert/strict'
import { devLoginBlocker, devUserId, isDevUser } from '../dev-login-policy'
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
