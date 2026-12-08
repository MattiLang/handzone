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
import 'dotenv/config'
import { readFileSync } from 'fs'
import { parseEnv, z, port } from 'znv'

// create environment schema
const envSchema = {
	/** Node Env */
	NODE_ENV: z.enum(['development', 'production']).default('development'),

	/** Port that this application runs on, defaults to 3000 */
	PORT: port().default(3000),
	TCP_PORT: port().default(4000),
	VNC_PORT: port().default(5900),
	HOSTNAME: z.string().default('localhost'),
	URL: z.string(),
	DOCKER_NETWORK: z.string(),

	/** Path to the config.json file */
	CONFIG_PATH: z.string().default('config.json'),
	LOGS_PATH: z.string().default('logs'),

	DATABASE_URL: z.string(),

	OAUTH_CLIENT_ID: z.string(),
	OAUTH_CLIENT_SECRET: z.string(),

	/** Comma-separated list of admin emails to auto-elevate on login */
	ADMIN_EMAILS: z.string().optional().default(''),

	/** Development login without SSO, for simulated robots only (see db/dev-login-policy.ts). Never in production. */
	DEV_LOGIN: z.boolean().default(false),

	/**
	 * Lab override: keep the development login working while a PHYSICAL robot is connected, only from
	 * DEV_LOGIN_ALLOWED_ADDRESSES. For supervised sessions at the robot until SSO is set up; switch off afterwards.
	 */
	DEV_LOGIN_PHYSICAL: z.boolean().default(false),
	/** Comma-separated client IP addresses that may use the development login with a physical robot */
	DEV_LOGIN_ALLOWED_ADDRESSES: z.string().default(''),
	/** Comma-separated development login names (e.g. "matti") that are teachers while a physical robot is connected */
	DEV_LOGIN_ADMINS: z.string().default(''),
}

// create config schema
const configSchema = z.object({
	/** Array of robot target objects */
	ROBOTS: z.array(z.object({
		name: z.string().regex(/^[a-z0-9_-]*$/),
		/** ur: Universal Robots over URScript (address, port). franka: Franka Research 3 through its driver service (driver) */
		type: z.enum(['ur', 'franka']).default('ur'),
		port: port().default(30003),
		vnc: port().optional(),
		/** Hostname of a UR controller; for franka the host of the driver service */
		address: z.string(),
		/** WebSocket URL of the robot's driver service (drivers/franka), e.g. ws://fr3-driver:8765 */
		driver: z.string().regex(/^wss?:\/\//, 'driver must be a ws:// or wss:// URL').optional(),
		camera: z.array(z.object({
			name: z.string(),
			address: z.string(),
		})).default([]),
	}).refine(robot => robot.type !== 'franka' || robot.driver, { message: 'A franka robot needs a driver URL' })).default([]),

	/** Virtual polyscope options */
	DOCKER: z.object({
		OPTIONS: z.any(),
		MAX_VIRTUAL: z.number().default(3),
		/** Image of the simulated FR3 driver (drivers/franka/Dockerfile) for virtual FR3 sessions */
		FRANKA_IMAGE: z.string().default('handzone-franka-sim:latest'),
	}),

	/** OAuth options */
	OAUTH: z.object({
		name: z.string().optional(),
		authorization_endpoint: z.string(),
		token_endpoint: z.string(),
		userinfo_endpoint: z.string(),
		claims: z.object({
			id: z.string(),
			name: z.string(),
			email: z.string(),
		})
	}),
})

// eslint-disable-next-line node/no-process-env
const envFile = parseEnv(process.env, envSchema)
if (envFile.DEV_LOGIN && envFile.NODE_ENV === 'production') {
	throw new Error('DEV_LOGIN must not be enabled in production')
}
if (envFile.DEV_LOGIN_PHYSICAL && !envFile.DEV_LOGIN) {
	throw new Error('DEV_LOGIN_PHYSICAL needs DEV_LOGIN')
}

// read the json file from the config path
const config = configSchema.parse(JSON.parse(readFileSync(envFile.CONFIG_PATH, 'utf-8')))

// export the environment
export const env = { ...envFile, ...config }
export default env
