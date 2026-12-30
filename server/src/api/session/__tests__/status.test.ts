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
import assert from 'node:assert/strict'
import { mkdtempSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { after, before, beforeEach, describe, it } from 'node:test'
import express from 'express'

// import types
import type { Server } from 'node:http'
import type { AddressInfo } from 'node:net'

// the logged-in users, by session id; no database is used
const users: Record<string, { id: string, admin: boolean }> = {
	student: { id: 'student', admin: false },
	teacher: { id: 'teacher', admin: true },
}

describe('changing the status of a booking', () => {
	let server: Server
	let updates: unknown[] = []

	before(async () => {
		// the server modules read their configuration on import
		Object.assign(process.env, {
			URL: 'http://localhost', DOCKER_NETWORK: 'none', DATABASE_URL: 'postgresql://unused@localhost/unused',
			OAUTH_CLIENT_ID: 'unused', OAUTH_CLIENT_SECRET: 'unused', LOGS_PATH: mkdtempSync(join(tmpdir(), 'handzone-logs-')),
		})
		const { lucia } = await import('@/server/db/auth')
		const { prisma } = await import('@/server/db')
		const { session } = await import('..')

		Object.defineProperty(lucia, 'validateSession', {
			value: async (id: string) => users[id]
				? { session: { id, userId: id, fresh: false }, user: users[id] }
				: { session: null, user: null }
		})
		Object.defineProperty(prisma, 'robotSessionRequest', {
			value: { update: async (args: unknown) => { updates.push(args); return {} } }
		})
		server = express().use('/session', session).listen(0, '127.0.0.1')
		await new Promise(resolve => server.once('listening', resolve))
	})

	beforeEach(() => { updates = [] })
	after(() => { server.close() })

	const setStatus = (as: string | null, status: string) =>
		fetch(`http://127.0.0.1:${(server.address() as AddressInfo).port}/session/booking/status`, {
			method: 'PUT',
			headers: { 'Content-Type': 'application/json', ...(as ? { Authorization: `Bearer ${as}` } : {}) },
			body: JSON.stringify({ user: 'student', status })
		})

	it('refuses a student, also for their own booking', async () => {
		assert.equal((await setStatus('student', 'ACCEPTED')).status, 403)
		assert.deepEqual(updates, [])
	})

	it('refuses someone who is not logged in', async () => {
		assert.equal((await setStatus(null, 'ACCEPTED')).status, 403)
		assert.deepEqual(updates, [])
	})

	it('lets a teacher accept and reject', async () => {
		assert.equal((await setStatus('teacher', 'ACCEPTED')).status, 200)
		assert.equal((await setStatus('teacher', 'REJECTED')).status, 200)
		assert.equal(updates.length, 2)
	})
})
