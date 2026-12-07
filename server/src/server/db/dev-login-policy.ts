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
}

/** Returns why the development login may not be used, or null when it may */
export const devLoginBlocker = (state: DevLoginState): string | null => {
	if (!state.enabled) return 'The development login is disabled.'
	if (state.nodeEnv === 'production') return 'The development login is not available in production.'
	if (state.configuredTypes.includes('ur')) return 'A physical UR robot is configured.'
	if (state.sessionKinds === null) return 'Robot connections cannot be checked yet.'
	if (state.sessionKinds.some(kind => kind !== 'simulated')) return 'A physical robot is connected.'
	return null
}

/** Lowercase id part derived from a display name */
export const devUserId = (name: string) => {
	const slug = name.trim().toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^-+|-+$/g, '').slice(0, 40)
	return slug ? `${DEV_USER_PREFIX}${slug}` : null
}
