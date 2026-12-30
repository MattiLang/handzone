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
import Docker from 'dockerode'
import type { DockerOptions } from 'dockerode'
import { existsSync } from 'fs'
import env from '../environment'
import EventEmitter from 'events'
import { Sema } from 'async-sema'
import { dockerLogger as logger } from '../logger'

// import types
import type { DockerEmitter } from './emitter'

export class DockerManager extends (EventEmitter as new () => DockerEmitter) {
	docker: Docker
	containers: Map<string, Docker.Container>
	_semaphore: Sema
	_slotMachine: Set<number>

	readonly enabled = env.DOCKER.MAX_VIRTUAL > 0

	constructor() {
		// initialize the EventEmitter
		super()

		// create the dockerode instance

		// Prefer unix socket if available; fall back to configured options
		const hasSocket = existsSync('/var/run/docker.sock')
		const options = hasSocket
			? ({ socketPath: '/var/run/docker.sock' } as unknown)
			: (env.DOCKER.OPTIONS as unknown)

		this.docker = new Docker(options as DockerOptions)
		this.containers = new Map()
		this._semaphore = new Sema(env.DOCKER.MAX_VIRTUAL)
		this._slotMachine = new Set([...Array(env.DOCKER.MAX_VIRTUAL).keys()].map(x => x + 1))

		if (!this.enabled) return
		logger.info('Connecting to docker...')

		// drain the semaphore until docker is available
		this._semaphore.drain()

		// ping docker to check connection
		this.docker.ping(async (err) => {
			if (err) {
				logger.error('Error connecting to docker', { error: err })
			} else {
				logger.info('Connected to docker')

				// close all virtual robots that are still running on start
				logger.info('Closing all virtual robots on start...')
				await this.closeAllVirtualRobots()

				logger.info('Docker available')
				for (let i = 0; i < env.DOCKER.MAX_VIRTUAL; i++) {
					this._semaphore.release()
				}
			}
		})
	}

	// request a new virtual robot (a URSim polyscope, or a simulated FR3), which will be spawned once it is available
	requestVirtualRobot = async (model: 'ur' | 'franka' = 'ur') => {
		logger.info('Requesting virtual robot...')

		// emit a capacity event if the semaphore is full
		if (this._semaphore['free'].length <= 0) {
			logger.info('Virtual robot capacity reached')
			this.emit('capacity')
		}

		// acquire a semaphore
		logger.info('Waiting for virtual robot capacity...')
		await this._semaphore.acquire()
		logger.info('Virtual robot capacity acquired', this._semaphore['free'].length)

		// aquire next available slot from the slot machine
		const slot = [...this._slotMachine.values()][0]
		if (!slot || !this._slotMachine.delete(slot)) {
			logger.error('No available slots in the slot machine')
			this._semaphore.release()
			throw new Error('No available slots in the slot machine')
		}

		// create and start the container; on failure, give the slot and the capacity back
		logger.info('Creating virtual robot...', { network: env.DOCKER_NETWORK, slot, model })
		let container: Docker.Container | undefined
		try {
			container = model === 'franka' ? await this._createFrankaContainer(slot) : await this._createUrContainer(slot)
			await container.start()

			// return the container info
			const name = await this._getName(container)
			this.containers.set(name, container)
			return await container.inspect()
		} catch (error) {
			logger.error('Could not start a virtual robot', { error, slot, model })
			await container?.remove({ force: true }).catch(() => {})
			this._slotMachine.add(slot)
			this._semaphore.release()
			throw error
		}
	}

	/** A URSim CB3 polyscope */
	_createUrContainer = (slot: number) => this.docker.createContainer({
		Image: 'ghcr.io/newmedia-centre/ursim_cb3:3.15.8',
		HostConfig: {
			RestartPolicy: { Name: 'always' },
			NetworkMode: env.DOCKER_NETWORK,
			PortBindings: {
				'30001/tcp': [{ HostPort: `3${slot.toString().padStart(2, '0')}01` }],
				'30002/tcp': [{ HostPort: `3${slot.toString().padStart(2, '0')}02` }],
				'30003/tcp': [{ HostPort: `3${slot.toString().padStart(2, '0')}03` }],
				'30004/tcp': [{ HostPort: `3${slot.toString().padStart(2, '0')}04` }],
				'30011/tcp': [{ HostPort: `3${slot.toString().padStart(2, '0')}11` }],
				'30012/tcp': [{ HostPort: `3${slot.toString().padStart(2, '0')}12` }],
				'30013/tcp': [{ HostPort: `3${slot.toString().padStart(2, '0')}13` }],
				'5900/tcp': [{ HostPort: `59${slot.toString().padStart(2, '0')}` }],
				'6080/tcp': [{ HostPort: `608${slot.toString().padStart(2, '0')}` }],
			}
		},
		ExposedPorts: {
			'30001/tcp': {},
			'30002/tcp': {},
			'30003/tcp': {},
			'30004/tcp': {},
			'30011/tcp': {},
			'30012/tcp': {},
			'30013/tcp': {},
			'5900/tcp': {},
			'6080/tcp': {},
		},
		Labels: {
			'slot': `${slot.toString().padStart(2, '0')}`,
			'handzone': 'virtual'
		},
	})

	/**
	 * A simulated FR3: the driver with its embedded simulator (drivers/franka/Dockerfile). The driver
	 * protocol has no authentication, so its port is published on the loopback interface only; the
	 * server normally reaches it on the shared Docker network.
	 */
	_createFrankaContainer = (slot: number) => this.docker.createContainer({
		Image: env.DOCKER.FRANKA_IMAGE,
		HostConfig: {
			RestartPolicy: { Name: 'always' },
			NetworkMode: env.DOCKER_NETWORK,
			PortBindings: {
				'8765/tcp': [{ HostIp: '127.0.0.1', HostPort: `3${slot.toString().padStart(2, '0')}65` }],
			},
		},
		ExposedPorts: { '8765/tcp': {} },
		Labels: {
			'slot': `${slot.toString().padStart(2, '0')}`,
			'handzone': 'virtual',
			'model': 'franka',
		},
	})

	// close a virtual polyscope instance
	closeVirtualRobot = async (name: string) => {
		// remove the container from the map
		const container = this.containers.get(name)
		if (container) {
			// release the slot from the slot machine
			const slot = (await container.inspect()).Config.Labels['slot']
			if (!slot) {
				logger.error('Found container without slot label!')
				throw new Error('Found container without slot label')
			}
			this._slotMachine.add(parseInt(slot))

			// stop and remove the container
			await container.stop()
			await container.remove()
			this.containers.delete(name)
		}

		// release the semaphore
		this._semaphore.release()
	}

	// close all virtual polyscope instances
	closeAllVirtualRobots = async () => {
		// find all containers with the label 'handzone=virtual'
		const containers = await this.docker.listContainers({ all: true, filters: { label: ['handzone=virtual'] } })

		// remove all found containers
		await Promise.all(containers.map(async container => {
			const name = await this._getName(this.docker.getContainer(container.Id))
			await this.docker.getContainer(container.Id).stop().catch(err => logger.warn('Error closing virtual robot', { error: err }))
			await this.docker.getContainer(container.Id).remove().catch(err => logger.error('Error closing virtual robot', { error: err }))
			this.containers.delete(name)
		}))
	}

	// get the current capacity of the semaphore
	getCapacity = () => {
		return this._semaphore['free'].length
	}

	_getName = async (container: Docker.Container) => {
		const info = await container.inspect()
		return info.Name.split('/')[1]!
	}
}

// init tcp server
// eslint-disable-next-line @typescript-eslint/no-explicit-any
export const docker: DockerManager = global.docker ?? new DockerManager()
export default docker

global.docker = docker