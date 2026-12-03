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

/** Conversions between UR rotation vectors and quaternions [x, y, z, w]. */

import type { Quaternion, Vec3 } from './types'

export const rotvecToQuaternion = ([rx, ry, rz]: number[]): Quaternion => {
	const angle = Math.hypot(rx!, ry!, rz!)
	if (angle < 1e-12) return [0, 0, 0, 1]
	const s = Math.sin(angle / 2) / angle
	return [rx! * s, ry! * s, rz! * s, Math.cos(angle / 2)]
}

export const quaternionToRotvec = ([x, y, z, w]: Quaternion): Vec3 => {
	const norm = Math.hypot(x, y, z, w)
	if (norm < 1e-12) throw new Error('Invalid quaternion')
	// use the shortest rotation (w >= 0)
	const sign = w < 0 ? -1 : 1
	const [qx, qy, qz, qw] = [x * sign / norm, y * sign / norm, z * sign / norm, w * sign / norm]
	const sinHalf = Math.hypot(qx, qy, qz)
	if (sinHalf < 1e-12) return [0, 0, 0]
	const angle = 2 * Math.atan2(sinHalf, qw)
	return [qx / sinHalf * angle, qy / sinHalf * angle, qz / sinHalf * angle]
}
