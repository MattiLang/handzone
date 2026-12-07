# Franka Research 3 model

The URDF and the visual meshes in this folder come from
[franka_description](https://github.com/frankaemika/franka_description), commit `7aeeddc`,
Copyright 2023 Franka Robotics GmbH, licensed under the Apache License 2.0
(see `LICENSE.txt` and `NOTICE.txt`).

Changes made here:

- `fr3.urdf` was generated from `robots/fr3/fr3.urdf.xacro` with `hand:=true ee_id:=franka_hand`,
  without ROS (standalone `xacro`), and the generator's local path was removed from its header.
- Only the visual meshes of the FR3 arm and the Franka Hand are included; the collision meshes are not.

The model is built in Unity by **HANDZONe → Build Robot From URDF** (`Assets/Editor/UrdfRobotBuilder.cs`).
Mesh paths `package://franka_description/...` resolve to this folder.
