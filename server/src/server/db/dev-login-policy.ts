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
 * Development login: lets anyone on the network log in under any name, without
 * SSO. It exists for developing clients against simulated robots only, so it is
 * refused whenever a physical robot could be reached.
 */

/** Ids of users created by the development login */
export const DEV_USER_PREFIX = 'dev:'

export const isDevUser = (id: string | null | undefined) => !!id && id.startsWith(DEV_USER_PREFIX)

export type DevLoginState = {
	enabled: boolean
	nodeEnv: 'development' | 'production'
	/** Types of the robots in the config (UR entries are physical controllers) */
	configuredTypes: string[]
	/** sessionKind of every connected robot; null when the robot manager is not running */
	sessionKinds: (string | undefined)[] | null
	/** Lab override (DEV_LOGIN_PHYSICAL): physical FR3 sessions allowed, from these client addresses only */
	physicalOverride?: { enabled: boolean, allowedAddresses: string[] }
}

/** Client address without the IPv4-mapped IPv6 prefix */
export const normalizeAddress = (address: string | null | undefined) =>
	(address ?? '').trim().replace(/^::ffff:/i, '')

/** Comma-separated list to trimmed entries */
export const parseList = (list: string) => list.split(',').map(entry => entry.trim()).filter(Boolean)

/** Whether a connected robot is (or could be) physical */
export const physicalRobotConnected = (state: Pick<DevLoginState, 'sessionKinds'>) =>
	state.sessionKinds !== null && state.sessionKinds.some(kind => kind !== 'simulated')

/**
 * Returns why the development login may not be used, or null when it may.
 * `address` is the client's IP address; only the physical override looks at it.
 */
export const devLoginBlocker = (state: DevLoginState, address?: string | null): string | null => {
	if (!state.enabled) return 'The development login is disabled.'
	if (state.nodeEnv === 'production') return 'The development login is not available in production.'
	if (state.configuredTypes.includes('ur')) return 'A physical UR robot is configured.'
	if (state.sessionKinds === null) return 'Robot connections cannot be checked yet.'
	if (physicalRobotConnected(state)) {
		const override = state.physicalOverride
		if (!override?.enabled) return 'A physical robot is connected.'
		const client = normalizeAddress(address)
		if (!client || !override.allowedAddresses.map(normalizeAddress).includes(client)) {
			return `A physical robot is connected, and ${client || 'this client'} is not allowed to use the development login with it.`
		}
	}
	return null
}

/**
 * Whether a development user counts as a teacher (admin). With a physical robot connected only
 * the names in the override's admin list do, whatever they ticked at login.
 */
export const devUserIsAdmin = (id: string, ticked: boolean, physical: boolean, admins: string[]) =>
	physical ? admins.map(name => devUserId(name)).includes(id) : ticked

/** Lowercase id part derived from a display name */
export const devUserId = (name: string) => {
	const slug = name.trim().toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^-+|-+$/g, '').slice(0, 40)
	return slug ? `${DEV_USER_PREFIX}${slug}` : null
}
