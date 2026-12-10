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

// import types
import type { RobotInfo as PublicRobotInfo, Booking } from '@/types/Socket/Index'

/** The robot types of the server configuration (env ROBOTS[].type) */
export type RobotType = 'ur' | 'franka'

/** The robot model a type stands for; the same strings as RobotDescription.model */
export const robotModel = (type: RobotType): string => {
	switch (type) {
		case 'franka': return 'franka_research_3'
		case 'ur': return 'universal_robots_ur'
	}
}

/**
 * The part of a robot's configuration that clients get: its name, address and model.
 * The configuration also holds driver URLs, ports and camera addresses, which stay on the server.
 */
export const publicRobotInfo = (info: { name: string, address: string, type: RobotType }): PublicRobotInfo => ({
	name: info.name,
	address: info.address,
	model: robotModel(info.type),
})

/** How far ahead a booking is listed before it starts */
export const BOOKING_LOOKAHEAD_MS = 15 * 60 * 1000

/**
 * The bookings a user gets listed: approved sessions that are running now or start within the lookahead.
 * `robots` gives each configured robot's type and whether it is connected and activated by a teacher.
 */
export const listBookings = (
	requests: { session: { start: Date, end: Date, robot: { name: string } } }[],
	robots: Map<string, { type: RobotType, available: boolean }>,
	now: Date,
): Booking[] => requests
	.filter(r => r.session.end >= now && r.session.start.getTime() <= now.getTime() + BOOKING_LOOKAHEAD_MS)
	.sort((a, b) => a.session.start.getTime() - b.session.start.getTime())
	.map(r => {
		const robot = robots.get(r.session.robot.name)
		return {
			robot: r.session.robot.name,
			...(robot ? { model: robotModel(robot.type) } : {}),
			available: !!robot?.available && r.session.start <= now,
			start: r.session.start.toISOString(),
			end: r.session.end.toISOString(),
		}
	})
