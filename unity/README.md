# HANDZONe Project

## Overview

The HANDZONe Virtual Reality application is a VR-Supported Hybrid Learning Environment for Architectural Robotics. 

This application features a digital twin of a robotic arm, providing users with tutorials to enhance their learning experience in the field of architectural robotics.

## Features

- **Digital Twin of Robotic Arm**: A virtual representation of a Universal Robot CB3 robot that allows users to interact and learn about its functionalities, connecting to either a simulated or real robot managed by the [HANDZONe Server](../server/README.md).
- **Interactive Tutorials**: Step-by-step guides that help users understand the operation and programming of the robotic arm.
- **Exercises**: Practical tasks designed to reinforce learning and provide hands-on experience with the robotic arm.
- **VR Support**: An immersive experience that allows users to engage with the content in a virtual reality environment.
- **Grasshopper integration**: Allows users to create a Grasshopper session to import meshes directly from Grasshopper to the 3D environment and the possibility to upload programs that have been created with Grasshopper [Robots plugin](https://github.com/visose/Robots). 

## Getting Started

1. Follow the [local setup](../README.md#getting-started) through the Compose step.
   Use Unity **6000.5.10f1**. Keep the full checkout together because Unity resolves
   `com.handzone.schema` from the adjacent `schema` directory.
2. Connect a headset or activate Meta XR Simulator as the OpenXR runtime on Windows.
3. Open the `unity` folder in Unity Hub. Allow time for package downloads, script
   compilation and asset import. The editor imports **Starter Assets** from the
   installed XR Interaction Toolkit when the sample is absent.
4. Open `Assets/Scenes/MainMenu.unity` and press Play. The default server is
   `http://127.0.0.1:3000`. For another machine, set the host, scheme and port on
   the scene's `GlobalClient` to match that server.
5. Sign in to the web app using SURFconext. Select Login in Unity and enter its PIN
   in the web app. Create a booking if your new database has no sessions.

## Troubleshooting

- **Missing SocketIO or SSH.NET assemblies** — Close Unity and run
  `docker compose up -d` from `server`. Check `docker compose logs unity-restore`.
  The one-time container should exit with code 0. It reads `Assets/packages.config`
  and writes to the ignored `Assets/Packages` directory. No host .NET SDK is required.
- **Missing XR assets** — In Package Manager, select XR Interaction Toolkit,
  open Samples and import Starter Assets. Existing imports are preserved.
- **Missing media or models** — Run `git lfs pull` at the repository root.
  Keep Git available on PATH for Unity's Git package dependencies.

## Contributing

We welcome contributions to the HANDZONe project! If you would like to contribute, please follow these steps:

1. Fork the repository.
2. Create a new branch for your feature or bug fix.
3. Make your changes and commit them.
4. Push your changes to your forked repository.
5. Submit a pull request.

## Contact

For any inquiries or feedback, please reach out to the project maintainers.