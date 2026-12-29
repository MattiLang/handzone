# HANDZONe Project

## Overview
HANDZONe server is a web application designed to control and monitor robots for a virtual reality environment. It provides a user-friendly interface for managing and requesting robot sessions for both simulated and real robots, monitoring their status, and interacting with them in real-time.

## Features
- **Robot Control**: Start, stop, and manage robot sessions for simulated and real robots.
- **Real-time Monitoring**: View the status and logs of robots in real-time.
- **User Authentication**: Secure access to the application with user roles (admin and regular users).
- **Virtual Reality Integration**: Control robots in a VR environment.
- **Grasshopper Integration**: Run programs inside Grasshopper with [https://github.com/visose/Robots](Robots) plugin. Uploading meshes from Grasshopper to the Virtual Reality session.
- **Logging**: Keep track of robot activities and errors through detailed logs.

## Prerequisites
Before you begin, ensure you have met the following requirements:
- **[Docker](https://www.docker.com/)**: For containerized deployment.

## Local Unity and URSim

From the `server` directory, copy `.env_template` to `.env` only if you do not already have one.
Set `COMPOSE_FILE=compose.local.yaml`, supply the SURFconext test client ID and secret,
and replace the example database credentials with a local user and URL-safe password.
Set `ADMIN_EMAILS` to the full email address returned by SURFconext. Multiple addresses
can be separated by commas. Use the same database credentials on subsequent starts.

```sh
docker compose up -d
```

Run Compose before opening Unity. The `unity-restore` service restores NuGet packages
into `../unity/Assets/Packages` and exits with code 0 on success. The app waits for
this step. Keep Docker Desktop file sharing enabled for the full checkout.
The stack includes PostgreSQL, a UR5 in URSim, and automatic Prisma migrations.
Open [Handzone](http://localhost:3000) or [URSim](http://127.0.0.1:6080/vnc.html?autoconnect=true).
The OAuth client must allow `http://localhost:3000/api/auth/oauth/callback`.
Port 3000 must be free. Use the **Real Robot** option in Unity for `robot-1`.
This local stack does not create on-demand virtual robots or mount the Docker socket.

Run `docker compose up -d` again after changing the email list. Removing an email
does not revoke an existing admin flag. Use `docker compose up -d --build` after source changes.
Use `docker compose down` to stop the stack. Adding `-v` deletes the database volume.

## Getting Started

### 1. Clone the Repository
Clone the project repository to your local machine:
```bash
git clone https://github.com/newmedia-centre/handzone.git
cd handzone/server
```

### 2. Set Up Environment Variables
Create a `.env` file from the root directory and configure the necessary environment variables. You can use the provided `.env_template` as a reference.

Admin users
- Set `ADMIN_EMAILS` in `.env` to a comma-separated list of emails that should be admins, for example:
  - `ADMIN_EMAILS="alice@example.com,bob@example.com"`
- When a user with a matching email signs in, they are automatically elevated to admin (`User.admin = true`).

Manual admin promotion
- Prisma Studio (UI):
  - `cd server && npx prisma studio`
  - Open the `User` table and set `admin` to `true` for the target user, then Save.
- Prisma CLI (SQL):
  - Host run: `cd server && npx prisma db execute --stdin <<<'UPDATE "User" SET "admin"=true WHERE "email"='''alice@example.com''' ;'`
  - In dev container:
    - `docker compose -f docker-compose-dev.yml exec app-dev sh`
    - Inside shell: `npx prisma db execute --stdin <<'SQL'
UPDATE "User" SET "admin"=true WHERE "email"='alice@example.com';
SQL`
  - Replace `alice@example.com` with the user’s email.

### 3. Initialize the database (first time)
Option A — using Docker (recommended): the dev compose applies migrations automatically on start, no manual step needed.

Option B — on host: apply the initial Prisma migration and generate the client:
```bash
cd server
npx prisma migrate dev --name init
npx prisma generate
```

### 4. Start the HANDZONe server
Use Docker Compose to start the application in development mode. Run the following command in the project directory:
```bash
# Run the server and database in the background
docker compose -f docker-compose-dev.yml up -d
```

### 5. Start the Docker Proxy (Optional)
> This step is optional and needed whenever you want to run the server and the Unity application on same machine.

To set up the Docker socket proxy, run:
```bash
# Run the Docker socket proxy in the background
docker compose -f docker-compose-proxy.yml up -d
```

### 6. Access the Application
Once the containers are running, you can access the application at `http://localhost:3000`.

## Local URSim (Optional)
Develop and test against a Universal Robots simulator without real hardware.

Why
- Exercise TCP (30003) and VNC flows locally.
- Match production robot interfaces and ports.

Start URSim
- Start the simulator in a separate compose file on the same network:
  - `docker compose -f docker-compose-ursim.yml up -d`
- Access the URSim UI (noVNC):
  - `http://localhost:6080/vnc.html?host=localhost&port=6080`

Run the server with URSim
- In Docker (recommended for network parity):
  1) Ensure `.env` has `DOCKER_NETWORK=handzone-network` (default).
  2) Start DB and server (server VNC proxy is fixed at 5900): `docker compose -f docker-compose-dev.yml up -d`
  3) Start URSim (maps host 5990 -> container 5900 to avoid conflict): `docker compose -f docker-compose-ursim.yml up -d`
  4) `server/config.json` uses `"address": "ursim"` so the server reaches URSim by service DNS on the shared network.

Docker connection
- Default (socket): the server connects via the mounted UNIX socket at `/var/run/docker.sock` (see `server/config.json → DOCKER.OPTIONS.socketPath`).
- TCP proxy option: start `docker-compose-proxy.yml` and switch `DOCKER.OPTIONS` accordingly.

Examples for `server/config.json`:

Socket on host or in container
```json
{
  "DOCKER": {
    "OPTIONS": { "socketPath": "/var/run/docker.sock" }
  }
}
```

TCP proxy from inside a container on the same network (proxy service name is `docker`):
```json
{
  "DOCKER": {
    "OPTIONS": { "host": "docker", "port": 2375 }
  }
}
```

TCP proxy from the host (server runs on your machine):
```json
{
  "DOCKER": {
    "OPTIONS": { "host": "localhost", "port": 2375 }
  }
}
```

Note: `server/docker-compose-proxy.yml` joins the `${DOCKER_NETWORK}` so the proxy is reachable as `docker` from other services in the same stack.

Compose naming
- The Compose project name is set to `handzone` in compose files. Container names include:
  - `handzone-db` (Postgres)
  - `handzone-dev` (dev server)
  - `handzone-docker` (socket proxy when used)
  - `handzone` (production app when using docker-compose.yml)

Prisma on startup
- The dev compose runs `prisma generate` and `prisma migrate deploy` before the server starts, ensuring tables like `Robot` exist.
 - Admin auto-elevation: the server checks `ADMIN_EMAILS` on session validation and updates the user record accordingly.

Port collision note (VNC)
- The server’s VNC proxy listens on 5900 and is mapped as `5900:5900` in dev compose.
- URSim’s VNC is exposed on `5990` on the host (container still listens on 5900). Use noVNC at 6080 if preferred.
- Virtual robots (auto‑spawned) bind host ports 5901, 5902, … for their VNC connections; they won’t conflict with the server’s 5900.

Alternative: run Node server on host
- If you run `npm run dev` on your host instead of in Docker, change `robot-1.address` in `server/config.json` to `"localhost"` while keeping URSim running via Docker.

## Franka Research 3 (optional)

HANDZONe talks to a Franka Research 3 through its driver service in
`drivers/franka` (see its README; it also contains a simulator, so no robot is
needed to develop). The server connects to the driver over WebSocket, like a
client, and reconnects when the driver restarts.

1. Start the driver, for example with the simulator:
   `cd drivers/franka && uv run handzone-franka --config config/simulation.toml --render`
2. Add the robot to `server/config.json`. `address` is informational for FR3
   entries; `driver` is the driver's WebSocket URL:

   ```json
   {
     "name": "fr3",
     "type": "franka",
     "address": "localhost",
     "driver": "ws://localhost:8765"
   }
   ```

   The driver listens on `127.0.0.1` by default. If the server runs in
   Docker, set the driver's `[server].host` so the container can reach it, and
   use that host in `driver`.
3. Apply the database migration that adds the `FRANKA_FR3` robot type
   (`npx prisma migrate deploy`; the dev compose does this on start).

The session then appears like a UR session. Clients command any robot with the
`robot:*` events (`robot:move`, `robot:preview`, `robot:jog`, `robot:gripper`,
`robot:stop`, `robot:recover`) and receive `robot:description`, `robot:state`
and `robot:result`; see `schema/src/Socket/Robot.ts`. The URScript events
(`motion:*`, `interfaces:*`, `internals:*`, `realtime:*`) exist only for UR
robots. The same control rules apply to all of them: a teacher's pause blocks
commands, the pendant owner has control, anyone may stop, and the robot stops
when the participant controlling it disconnects. Clearing an error on a
physical robot (`robot:recover`) is reserved for admins (teachers).

Tests: `npm test` runs the unit tests. With a driver running,
`FR3_DRIVER_URL=ws://127.0.0.1:8765 npm test` also runs an end-to-end session
test (`src/server/socket/__tests__/fr3-session.test.ts`); it moves the robot,
and refuses to run against a physical robot.

## Build for Production

### 1. Building the application
To build the application for production, run:
```bash
npm run build
```

### 2. Start the Production Server
After building, you can start the production server with:
```bash
npm start
```

## Notes on Database Setup
- The repository includes an initial Prisma migration under `prisma/migrations`. In production, the server runs `prisma migrate deploy` automatically on startup so a fresh DB is initialized.
- For local development, run `npx prisma migrate dev` once before `npm run dev` to create tables. No need to run `db push` if you use migrations.
- When you modify `schema.prisma`, run `npx prisma generate` (or just `npm run dev`, which runs `prisma generate`).

## Contributing
We welcome contributions to the HANDZONe project! If you would like to contribute, please follow these steps.
1. Fork the repository.
2. Create a new branch for your feature or bug fix.
3. Make your changes and commit them.
4. Push your changes to your forked repository.
5. Submit a pull request.

## Contact
For any inquiries or feedback, please reach out to the project maintainers.
