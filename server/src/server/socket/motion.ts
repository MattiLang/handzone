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
import { env } from '@/server/environment'
import { guard } from './control'

// import types
import type { Socket } from 'socket.io'
import type { NamespaceClientToServerEvents, NamespaceServerToClientEvents, InterServerEvents, NamespaceSocketData } from './interface'
import type { RobotControl } from './control'
import type { Logger } from 'winston'

export const handleMotionEvents = (socket: Socket<NamespaceClientToServerEvents, NamespaceServerToClientEvents, InterServerEvents, NamespaceSocketData>, control: RobotControl, logger: Logger) => {

	// commands are only forwarded if the socket may control the robot and all values are numeric
	const onReject = (reason: string) => logger.warn(`Rejected robot command: ${reason}`, { user: socket.data.user.id })

	// stops the robot; allowed for every participant, also while the robot is paused
	socket.on('motion:emergency_stop', () => {
		control.stop('stop requested', { user: socket.data.user.id }).catch(() => {})
	})

	// handle the motion:conveyor_pulse_decode event
	socket.on('motion:conveyor_pulse_decode', guard(socket, control, ({ type, A, B }) => {
		socket.data.robot.send(`conveyor_pulse_decode(${type},${A},${B})\n`)
	}, { onReject }))

	// handle the motion:encoder_enable_pulse_decode event
	socket.on('motion:encoder_enable_pulse_decode', guard(socket, control, ({ encoder_index, decoder_type, A, B }) => {
		socket.data.robot.send(`encoder_enable_pulse_decode(${encoder_index},${decoder_type},${A},${B})\n`)
	}, { onReject }))

	// handle the motion:encoder_enable_set_tick_count event
	socket.on('motion:encoder_enable_set_tick_count', guard(socket, control, ({ encoder_index, range_id }) => {
		socket.data.robot.send(`encoder_enable_set_tick_count(${encoder_index},${range_id})\n`)
	}, { onReject }))

	// handle the motion:encoder_get_tick_count event
	socket.on('motion:encoder_get_tick_count', guard(socket, control, async ({ encoder_index }, callback) => {
		const instruction = `def get_value():\nsocket_open("${env.HOSTNAME}", ${env.TCP_PORT}, "socket_value")\nvalue=encoder_get_tick_count(${encoder_index})\nsocket_send_string(to_str(value), "socket_value")\nend\n`
		try {
			const res = await socket.data.robot.sendCallback(instruction)
			const count = JSON.parse(res.toString('utf8'))
			callback(true, { count })
		} catch (e) {
			callback(false, 'Error getting inverse kinematics')
		}
	}, { onReject }))

	// handle the motion:set_pose event
	socket.on('motion:set_tcp', guard(socket, control, (pose) => {
		socket.data.robot.send(`set_tcp(p[${pose}])\n`)
	}, { onReject }))

	// handle the motion:encoder_set_tick_count event
	socket.on('motion:encoder_set_tick_count', guard(socket, control, ({ encoder_index, count }) => {
		socket.data.robot.send(`encoder_set_tick_count(${encoder_index},${count})\n`)
	}, { onReject }))

	// handle the motion:encoder_unwind_delta_tick_count event
	socket.on('motion:encoder_unwind_delta_tick_count', guard(socket, control, async ({ encoder_index, delta_tick_count }, callback) => {
		const instruction = `def get_value():\nsocket_open("${env.HOSTNAME}", ${env.TCP_PORT}, "socket_value")\nvalue=encoder_unwind_delta_tick_count(${encoder_index}, ${delta_tick_count})\nsocket_send_string(to_str(value), "socket_value")\nend\n`
		try {
			const res = await socket.data.robot.sendCallback(instruction)
			const count = JSON.parse(res.toString('utf8'))
			callback(true, { count })
		} catch (e) {
			callback(false, 'Error getting inverse kinematics')
		}
	}, { onReject }))

	// handle the motion:end_force_mode event
	socket.on('motion:end_force_mode', guard(socket, control, () => {
		socket.data.robot.send(`end_force_mode()\n`)
	}, { onReject }))

	// handle the motion:end_freedrive_mode event
	socket.on('motion:end_freedrive_mode', guard(socket, control, () => {
		socket.data.robot.send(`end_freedrive_mode()\n`)
	}, { onReject }))

	// handle the motion:end_teach_mode event
	socket.on('motion:end_teach_mode', guard(socket, control, () => {
		socket.data.robot.send(`end_teach_mode()\n`)
	}, { onReject }))

	// handle the motion:force_mode event
	socket.on('motion:force_mode', guard(socket, control, ({ task_frame, selection_vector, wrench, type, limits }) => {
		socket.data.robot.send(`force_mode([${task_frame}],[${selection_vector}],[${wrench}],${type},[${limits}])\n`)
	}, { onReject }))

	// handle the motion:force_mode_set_damping event
	socket.on('motion:force_mode_set_damping', guard(socket, control, (damping) => {
		socket.data.robot.send(`force_mode_set_damping(${damping})\n`)
	}, { onReject }))

	// handle the motion:freedrive_mode event
	socket.on('motion:freedrive_mode', guard(socket, control, () => {
		socket.data.robot.send(`freedrive_mode()\n`)
	}, { onReject }))

	// handle the motion:freedrive_mode_no_incorrect_payload_check event
	socket.on('motion:freedrive_mode_no_incorrect_payload_check', guard(socket, control, () => {
		socket.data.robot.send(`freedrive_mode_no_incorrect_payload_check()\n`)
	}, { onReject }))

	// handle the motion:get_conveyor_tick_count event
	socket.on('motion:get_conveyor_tick_count', guard(socket, control, async (callback) => {
		const instruction = `def get_value():\nsocket_open("${env.HOSTNAME}", ${env.TCP_PORT}, "socket_value")\nvalue=get_conveyor_tick_count()\nsocket_send_string(to_str(value), "socket_value")\nend\n`
		try {
			const res = await socket.data.robot.sendCallback(instruction)
			const count = JSON.parse(res.toString('utf8'))
			callback(true, { count })
		} catch (e) {
			callback(false, 'Error getting inverse kinematics')
		}
	}, { onReject }))

	// handle the motion:get_target_tcp_pose_along_path event
	socket.on('motion:get_target_tcp_pose_along_path', guard(socket, control, async (callback) => {
		const instruction = `def get_value():\nsocket_open("${env.HOSTNAME}", ${env.TCP_PORT}, "socket_value")\nvalue=get_target_tcp_pose_along_path()\nsocket_send_string(to_str(value), "socket_value")\nend\n`
		try {
			const res = await socket.data.robot.sendCallback(instruction)
			const pose = JSON.parse(res.toString('utf8'))
			callback(true, { pose })
		} catch (e) {
			callback(false, 'Error getting inverse kinematics')
		}
	}, { onReject }))

	// handle the motion:get_target_tcp_speed_along_path event
	socket.on('motion:get_target_tcp_speed_along_path', guard(socket, control, async (callback) => {
		const instruction = `def get_value():\nsocket_open("${env.HOSTNAME}", ${env.TCP_PORT}, "socket_value")\nvalue=get_target_tcp_speed_along_path()\nsocket_send_string(to_str(value), "socket_value")\nend\n`
		try {
			const res = await socket.data.robot.sendCallback(instruction)
			const speed = JSON.parse(res.toString('utf8'))
			callback(true, { speed })
		} catch (e) {
			callback(false, 'Error getting inverse kinematics')
		}
	}, { onReject }))

	// handle the motion:movec event
	socket.on('motion:movec', guard(socket, control, ({ pose_via, pose_to, a, v, r, mode }) => {
		socket.data.robot.send(`movec(p[${pose_via}],p[${pose_to}],a=${a},v=${v},r=${r},mode=${mode})\n`)
	}, { onReject }))

	// handle the motion:movej event
	socket.on('motion:movej', guard(socket, control, ({ q, a, v, t, r }) => {
		socket.data.robot.send(`movej([${q}],a=${a},v=${v},t=${t},r=${r})\n`)
	}, { onReject }))

	// handle the motion:movel event
	socket.on('motion:movel', guard(socket, control, ({ pose, a, v, t, r }) => {
		socket.data.robot.send(`movel(p[${pose}], a=${a}, v=${v}, t=${t}, r=${r})\n`)
	}, { onReject }))

	// handle the motion:movep event
	socket.on('motion:movep', guard(socket, control, ({ pose, a, v, r }) => {
		socket.data.robot.send(`movep(p[${pose}], a=${a}, v=${v}, r=${r})\n`)
	}, { onReject }))

	// handle the motion:pause_on_error_code event
	socket.on('motion:pause_on_error_code', guard(socket, control, ({ code, argument }) => {
		socket.data.robot.send(`pause_on_error_code(${code}${argument ? `, ${argument}` : ''})\n`)
	}, { onReject }))

	// handle the motion:position_deviation_warning event
	socket.on('motion:position_deviation_warning', guard(socket, control, ({ enabled, threshold }) => {
		socket.data.robot.send(`position_deviation_warning(${enabled}${threshold ? `, ${threshold}` : ''})\n`)
	}, { onReject }))

	// handle the motion:reset_revolution_counter event
	socket.on('motion:reset_revolution_counter', guard(socket, control, (qNear) => {
		socket.data.robot.send(`reset_revolution_counter(${qNear ? `qNear=[${qNear}]` : ''})\n`)
	}, { onReject }))

	// handle the motion:servoj event
	socket.on('motion:servoj', guard(socket, control, ({ q, a, v, t, lookahead_time, gain }) => {
		socket.data.robot.send(`servoj([${q}], a=${a}, v=${v}${t ? `, t=${t}` : ''}${lookahead_time ? `, lookahead_time=${lookahead_time}` : ''}${gain ? `, gain=${gain}` : ''})\n`)
	}, { onReject }))

	// handle the motion:set_conveyor_tick_count event
	socket.on('motion:set_conveyor_tick_count', guard(socket, control, ({ tick_count, absolute_encoder_resolution }) => {
		socket.data.robot.send(`set_conveyor_tick_count(${tick_count}${absolute_encoder_resolution ? `, absolute_encoder_resolution=${absolute_encoder_resolution}` : ''})\n`)
	}, { onReject }))

	// handle the motion:set_pos event
	socket.on('motion:set_pos', guard(socket, control, (q) => {
		socket.data.robot.send(`set_pos([${q}])\n`)
	}, { onReject }))

	// handle the motion:set_safety_mode_transition_hardness event
	socket.on('motion:set_safety_mode_transition_hardness', guard(socket, control, (type) => {
		socket.data.robot.send(`set_safety_mode_transition_hardness(${type})\n`)
	}, { onReject }))

	// handle the motion:speedj event
	socket.on('motion:speedj', guard(socket, control, ({ qd, a, t }) => {
		socket.data.robot.send(`speedj([${qd}],a=${a}${t ? `,t=${t}` : ''})\n`)
	}, { onReject }))

	// handle the motion:speedl event
	socket.on('motion:speedl', guard(socket, control, ({ xd, a, t, aRot }) => {
		socket.data.robot.send(`speedl([${xd}],a=${a}${t ? `,t=${t}` : ''}${aRot ? `,aRot=${aRot}` : ''})\n`)
	}, { onReject }))

	// handle the motion:stop_conveyor_tracking event
	socket.on('motion:stop_conveyor_tracking', guard(socket, control, (a) => {
		socket.data.robot.send(`stop_conveyor_tracking(${a ? `a=[${a}]` : ''})\n`)
	}, { onReject }))

	// handle the motion:stopj event
	socket.on('motion:stopj', guard(socket, control, (a) => {
		socket.data.robot.send(`stopj(${a})\n`)
	}, { anyParticipant: true, onReject }))

	// handle the motion:stopl event
	socket.on('motion:stopl', guard(socket, control, ({ a, aRot }) => {
		socket.data.robot.send(`stopl(${a}${aRot ? `,aRot=${aRot}` : ''})\n`)
	}, { anyParticipant: true, onReject }))

	// handle the motion:teach_mode event
	socket.on('motion:teach_mode', guard(socket, control, () => {
		socket.data.robot.send(`teach_mode()\n`)
	}, { onReject }))

	// handle the motion:track_conveyor_circular event
	socket.on('motion:track_conveyor_circular', guard(socket, control, ({ center, ticksPerRevolution, rotateTool, encoderIndex }) => {
		socket.data.robot.send(`track_conveyor_circular([${center}], ${ticksPerRevolution}, ${rotateTool}${encoderIndex ? `, encoder_index=${encoderIndex}` : ''})\n`)
	}, { onReject }))

	// handle the motion:track_conveyor_linear event
	socket.on('motion:track_conveyor_linear', guard(socket, control, ({ direction, ticksPerMeter, encoderIndex }) => {
		socket.data.robot.send(`track_conveyor_linear([${direction}], ${ticksPerMeter}${encoderIndex ? `, encoder_index=${encoderIndex}` : ''})\n`)
	}, { onReject }))

}