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
import { env } from '../environment'
import { devLoginBlocker, devUserIsAdmin, isDevUser, parseList, physicalRobotConnected } from './dev-login-policy'

export { isDevUser, devUserId, DEV_USER_PREFIX, normalizeAddress } from './dev-login-policy'

/** Lab override settings from the environment */
const physicalOverride = () => ({
	enabled: env.DEV_LOGIN_PHYSICAL,
	allowedAddresses: parseList(env.DEV_LOGIN_ALLOWED_ADDRESSES),
})

/** sessionKind of every connected robot, null when the robot manager is not running */
const sessionKinds = () => global.robots
	? [...global.robots.connections.values()].map(connection => connection.driver.description?.sessionKind)
	: null

/** Why the development login may not be used right now from `address`, or null when it may */
export const currentDevLoginBlocker = (address?: string | null) => devLoginBlocker({
	enabled: env.DEV_LOGIN,
	nodeEnv: env.NODE_ENV,
	configuredTypes: env.ROBOTS.map(robot => robot.type),
	// read through the global, so importing this module never starts the robot manager
	sessionKinds: sessionKinds(),
	physicalOverride: physicalOverride(),
}, address)

/** A development user with the admin flag that applies right now (see devUserIsAdmin) */
export const withDevAdmin = <T extends { id: string, admin: boolean }>(user: T): T => {
	if (!isDevUser(user.id)) return user
	const physical = physicalRobotConnected({ sessionKinds: sessionKinds() })
	return { ...user, admin: devUserIsAdmin(user.id, user.admin, physical, parseList(env.DEV_LOGIN_ADMINS)) }
}
