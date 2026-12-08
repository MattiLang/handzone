import { describe, it } from 'node:test'
import assert from 'node:assert/strict'
import { chooseRealSession } from '../real-session'

const request = (name: string, id = name) => ({ id, session: { robot: { name } } })

describe('choosing the session of a real robot request', () => {
	it('takes the only approved session when no robot is named', () => {
		assert.deepEqual(chooseRealSession([request('fr3')]), { request: request('fr3') })
		assert.deepEqual(chooseRealSession([request('fr3', 'a'), request('fr3', 'b')]), { request: request('fr3', 'a') })
	})

	it('refuses when nothing is approved', () => {
		assert.match((chooseRealSession([]) as { error: string }).error, /approved scheduled session/)
		assert.match((chooseRealSession([], 'fr3') as { error: string }).error, /No approved session for robot fr3/)
	})

	it('asks to choose when sessions for several robots are approved', () => {
		const result = chooseRealSession([request('fr3'), request('fr3-rehearsal')]) as { error: string }
		assert.match(result.error, /several robots right now \(fr3, fr3-rehearsal\): choose one/)
	})

	it('takes the named robot, and only one the user is approved for', () => {
		const requests = [request('fr3'), request('fr3-rehearsal')]
		assert.deepEqual(chooseRealSession(requests, 'fr3-rehearsal'), { request: request('fr3-rehearsal') })
		assert.match((chooseRealSession(requests, 'ur') as { error: string }).error, /No approved session for robot ur/)
	})
})
