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
 * Which approved session a `real` request is for. A user can hold approved sessions for several
 * robots at the same time; the client then names the robot, otherwise the request is ambiguous.
 */
export const chooseRealSession = <T extends { session: { robot: { name: string } } }>(
	requests: T[],
	robotName?: string | null,
): { request: T } | { error: string } => {
	if (robotName) {
		const request = requests.find(r => r.session.robot.name === robotName)
		return request ? { request } : { error: `No approved session for robot ${robotName} right now.` }
	}
	if (requests.length === 0) return { error: 'Cound not find an approved scheduled session for the user' }
	const names = [...new Set(requests.map(r => r.session.robot.name))]
	if (names.length > 1) {
		return { error: `You have approved sessions for several robots right now (${names.join(', ')}): choose one.` }
	}
	return { request: requests[0]! }
}
