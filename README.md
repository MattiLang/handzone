# HANDZONe Project<br/>

## Overview
**HANDZONe** project is a set of application that is designed to control and monitor robots for a **virtual reality** environment.

Currently, it's been developed to support the **Hybrid Learning Environment for Architectural Robotics** project.

It provides a user-friendly interface for managing and requesting robot sessions for both **simulated** and **real robots**, monitoring their status.

These sessions can be used to interact with robots in real-time inside a virtual reality application and/or by running programs inside Grasshopper with the Robots plugin and uploading these to the Virtual Reality sessions.

**[Applications](#applications)** • **[Features](#features)** • **[Prerequisites](#prerequisites)** • **[Getting Started](#getting-started)** • **[Contributing](#contributing)** • **[Contact](#contact)**


### Applications
- **[HANDZONe Server](server/README.md)**: The backend server for the HANDZONe project.
- **[HANDZONe Virtual Reality application](unity/README.md)**: The VR app for the HANDZONe project.
- **[HANDZONe Grasshopper plugin](grasshopper/README.md)**: The Grasshopper plugin for the HANDZONe project.

## Features

### VR Application  
- **Immersive Login System** - Secure authentication in virtual environment  
  ![VR Login](recordings/handzone-vr-login.gif)  
  
- **Multiplayer Collaboration** - Work together in shared virtual spaces
  
https://github.com/user-attachments/assets/0f91d174-672c-4f03-8a2c-706d82a56fa1
  
- **Physical Robot Control** - Operate real UR robots from within VR  

https://github.com/user-attachments/assets/e094eff1-8125-4c25-aae6-1baa6d5c1749
  
- **Interactive Tutorials** - Learn robot programming through guided lessons  

https://github.com/user-attachments/assets/39c3267a-9358-431a-9df5-e4744de90e9f

- **Virtual Robot Simulation** - Practice with virtualized robots before using physical hardware

https://github.com/user-attachments/assets/c3ff9a0e-e38f-41bb-8241-057fa040d8e5

### Web Interface  
- **Student Request System** - Request access to robot resources  
  ![Student Request](recordings/student-request.gif)  
  
- **Teacher Dashboard** - Monitor student activity and robot usage  
  ![Teacher Logs](recordings/teacher-logs.gif)  
  
- **Request Management** - Review and approve student access requests  
  ![Request Approval](recordings/teacher-request-accepted.gif)  
  
- **Real-time Monitoring** - Track robot status and operations  
  ![Robot Monitoring](recordings/teacher-robot-monitoring.gif)  
  
### Additional Features  
- **Grasshopper Plugin** - Program robots using parametric design workflows  
- **Docker Containerization** - Deploy virtualized robots on demand  
- **Cross-Platform Compatibility** - Seamless experience across VR, desktop, and web  
- **Role-Based Access Control** - Customized interfaces for students, teachers, and administrators
  ![Teacher Logs](https://github.com/newmedia-centre/handzone/blob/main/recordings/teacher-logs.gif)

## Prerequisites

Install [Git](https://git-scm.com/downloads) with [Git LFS](https://git-lfs.com/),
[Docker Desktop](https://www.docker.com/) with Linux containers, and
[Unity Editor 6000.5.10f1](https://unity.com/download). For VR, use a compatible
headset or Meta XR Simulator on Windows. Internet access is required on first launch.

## Getting Started

### 1. Clone the full repository

```sh
git lfs install
git clone https://github.com/newmedia-centre/handzone.git
cd handzone/server
```

Keep the server, Unity project and shared schema together in this checkout.

### 2. Configure and start the local stack

Copy `.env_template` to `.env` in the server directory. Uncomment
`COMPOSE_FILE=compose.local.yaml`, set the database user and URL-safe password,
and fill in the SURFconext test client ID and secret. Set `ADMIN_EMAILS` to the
email returned by SURFconext for the first admin. Keep credentials out of Git.
See [local server setup](server/README.md#local-unity-and-ursim) for the OAuth callback.

```sh
docker compose up -d
```

Wait for the command to finish before opening Unity. Compose restores the Unity
NuGet packages, starts PostgreSQL and the UR5 simulator, and runs the server
with database migrations. Sign in at [Handzone](http://localhost:3000).

### 3. Open Unity and pair

Open the `unity` folder in Unity Hub and wait for the first import to finish.
Unity imports XR Interaction Toolkit Starter Assets automatically. Open
`Assets/Scenes/MainMenu.unity`, press Play, select Login and enter the displayed
PIN in the web app. For the local URSim robot, select **Real Robot** and `robot-1`.

See the [Unity guide](unity/README.md) for troubleshooting and remote servers.
[Grasshopper](grasshopper/README.md) is optional and requires Rhino and the Robots plugin.

## Contributing
We welcome contributions to the HANDZONe project! If you would like to contribute, please follow these steps:
1. Fork the repository.
2. Create a new branch for your feature or bug fix.
3. Make your changes and commit them.
4. Push your changes to your forked repository.
5. Submit a pull request.

## Contact
For any inquiries or feedback, please reach out to the project maintainers.
