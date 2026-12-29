/** Information about all the robot sessions currently available */
export type SessionsOut = {
	/** the capacity for new virtual robots */
	capacity: number
	/** The available virtual robot sessions */
	sessions: RobotSession[]
}

export type SessionType = 'exercises' | 'sandbox'

/** The robot model of a virtual robot (the same string as RobotDescription.model) */
export type VirtualRobotModel = 'universal_robots_ur' | 'franka_research_3'

/** virtual:robot: start a virtual robot of the given model, one per request (like 'virtual', which starts a UR) */
export type VirtualRobotIn = {
	/** The session type */
	type: SessionType
	/** The robot model */
	model: VirtualRobotModel
}

/** Information about a real robot */
export type RobotInfo = {
	/** The name of the robot */
	name: string
	/** The address of the robot */
	address: string
	/** The robot model, the same string as RobotDescription.model (e.g. universal_robots_ur, franka_research_3) */
	model?: string
}

/** Information about a robot session */
export type RobotSession = {
	/** The name of the robot */
	name: string
	/** The address of the robot */
	address: string
	/** The robot model, the same string as RobotDescription.model (e.g. universal_robots_ur, franka_research_3) */
	model?: string
	/** The session type */
	type: SessionType
	/** The names of users in the session */
	users: string[]
}

/** Join Session Payload. */
export type JoinSessionOut = {
	/** The address of the socket namespace this session runs on. */
	robot: RobotInfo
	/** The token needed to join the session. */
	token: string
}
/** An approved booking of a real robot for the user, running now or starting soon */
export type Booking = {
	/** The name of the robot, to pass to `real` */
	robot: string
	/** The robot model, the same string as RobotDescription.model */
	model?: string
	/** Whether `real` can join it now: the session has started and the robot is connected and activated by a teacher */
	available: boolean
	/** When the session starts (ISO 8601, UTC) */
	start: string
	/** When the session ends (ISO 8601, UTC) */
	end: string
}

/** The user's approved bookings of real robots that are running now or start within 15 minutes */
export type BookingsOut = {
	bookings: Booking[]
}
