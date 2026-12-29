namespace Schema.Socket.Robot
{
    using System;
    using System.Collections.Generic;

    using System.Globalization;
    using Newtonsoft.Json;
    using Newtonsoft.Json.Converters;

    /// <summary>
    /// robot:move
    /// </summary>
    public partial class RobotMoveIn
    {
        /// <summary>
        /// Fraction (0, 1] of the session's maximum dynamics (default 0.5)
        /// </summary>
        [JsonProperty("speed", NullValueHandling = NullValueHandling.Ignore)]
        public double? Speed { get; set; }

        [JsonProperty("target")]
        public RobotTargetIn Target { get; set; }
    }

    /// <summary>
    /// Target of a move or preview
    /// </summary>
    public partial class RobotTargetIn
    {
        /// <summary>
        /// Redundancy: joint 3 position [rad] for robots with the elbow capability (kind pose);
        /// omitted = nearest
        /// </summary>
        [JsonProperty("elbow", NullValueHandling = NullValueHandling.Ignore)]
        public double? Elbow { get; set; }

        [JsonProperty("kind")]
        public RobotTargetKindEnum Kind { get; set; }

        /// <summary>
        /// TCP orientation quaternion [x, y, z, w] (kind pose and linear)
        /// </summary>
        [JsonProperty("orientation", NullValueHandling = NullValueHandling.Ignore)]
        public List<double> Orientation { get; set; }

        /// <summary>
        /// TCP poses visited in order in one motion (kind pose_path), at most 50; each is solved
        /// from the previous one
        /// </summary>
        [JsonProperty("poses", NullValueHandling = NullValueHandling.Ignore)]
        public List<RobotPathPoseIn> Poses { get; set; }

        /// <summary>
        /// TCP position [x, y, z] in m (kind pose and linear)
        /// </summary>
        [JsonProperty("position", NullValueHandling = NullValueHandling.Ignore)]
        public List<double> Position { get; set; }

        /// <summary>
        /// Joint positions [rad] (kind joints)
        /// </summary>
        [JsonProperty("q", NullValueHandling = NullValueHandling.Ignore)]
        public List<double> Q { get; set; }

        /// <summary>
        /// Joint configurations [rad] passed in order (kind joint_path), at most 500
        /// </summary>
        [JsonProperty("waypoints", NullValueHandling = NullValueHandling.Ignore)]
        public List<List<double>> Waypoints { get; set; }
    }

    /// <summary>
    /// One pose of a pose_path
    /// </summary>
    public partial class RobotPathPoseIn
    {
        /// <summary>
        /// Joint 3 position [rad]; omitted = nearest to the previous pose. Not with linear.
        /// </summary>
        [JsonProperty("elbow", NullValueHandling = NullValueHandling.Ignore)]
        public double? Elbow { get; set; }

        /// <summary>
        /// Reach this pose along a straight TCP line from the previous one (default false: any path)
        /// </summary>
        [JsonProperty("linear", NullValueHandling = NullValueHandling.Ignore)]
        public bool? Linear { get; set; }

        /// <summary>
        /// TCP orientation quaternion [x, y, z, w]
        /// </summary>
        [JsonProperty("orientation")]
        public List<double> Orientation { get; set; }

        /// <summary>
        /// TCP position [x, y, z] in m
        /// </summary>
        [JsonProperty("position")]
        public List<double> Position { get; set; }
    }

    /// <summary>
    /// robot:preview: validates a target and computes the joint motion without moving
    /// </summary>
    public partial class RobotPreviewIn
    {
        [JsonProperty("target")]
        public RobotTargetIn Target { get; set; }
    }

    /// <summary>
    /// robot:jog: velocity with a time-to-live (deadman). Send again with the same id, e.g.
    /// every 50 ms while a button is held.
    /// </summary>
    public partial class RobotJogIn
    {
        /// <summary>
        /// Chosen by the client, at most 40 characters; the same id keeps the jog going
        /// </summary>
        [JsonProperty("id")]
        public string Id { get; set; }

        [JsonProperty("mode")]
        public RobotJogModeEnum Mode { get; set; }

        /// <summary>
        /// The robot decelerates to rest when no refresh arrives within this time [ms] (default 200,
        /// capped by the driver)
        /// </summary>
        [JsonProperty("ttlMs", NullValueHandling = NullValueHandling.Ignore)]
        public double? TtlMs { get; set; }

        /// <summary>
        /// joint: one velocity per joint [rad/s]. cartesian: [vx, vy, vz, wx, wy, wz] in the base
        /// frame [m/s, rad/s]
        /// </summary>
        [JsonProperty("velocity")]
        public List<double> Velocity { get; set; }
    }

    /// <summary>
    /// robot:gripper
    /// </summary>
    public partial class RobotGripperIn
    {
        [JsonProperty("action")]
        public RobotGripperActionEnum Action { get; set; }

        /// <summary>
        /// Grasp force [N]
        /// </summary>
        [JsonProperty("force", NullValueHandling = NullValueHandling.Ignore)]
        public double? Force { get; set; }

        /// <summary>
        /// Finger speed [m/s]
        /// </summary>
        [JsonProperty("speed", NullValueHandling = NullValueHandling.Ignore)]
        public double? Speed { get; set; }

        /// <summary>
        /// Width [m] for move, and for grasp of an object of known width
        /// </summary>
        [JsonProperty("width", NullValueHandling = NullValueHandling.Ignore)]
        public double? Width { get; set; }
    }

    /// <summary>
    /// The answer to a command (acknowledgement) and its final result (robot:result)
    /// </summary>
    public partial class RobotResultOut
    {
        /// <summary>
        /// Reason code, e.g. joint_limits, workspace, unreachable, stopped, not_supported (see the
        /// driver protocol)
        /// </summary>
        [JsonProperty("code", NullValueHandling = NullValueHandling.Ignore)]
        public string Code { get; set; }

        [JsonProperty("command")]
        public RobotCommandEnum Command { get; set; }

        /// <summary>
        /// Command id (for a jog, the client's id)
        /// </summary>
        [JsonProperty("id")]
        public string Id { get; set; }

        /// <summary>
        /// Explanation written for people, can be shown in VR
        /// </summary>
        [JsonProperty("message", NullValueHandling = NullValueHandling.Ignore)]
        public string Message { get; set; }

        /// <summary>
        /// Preview of a pose_path: the joint configuration at each pose [rad] (also contained in
        /// waypoints)
        /// </summary>
        [JsonProperty("poseQ", NullValueHandling = NullValueHandling.Ignore)]
        public List<List<double>> PoseQ { get; set; }

        /// <summary>
        /// Final joint configuration of a move or preview [rad]
        /// </summary>
        [JsonProperty("qGoal", NullValueHandling = NullValueHandling.Ignore)]
        public List<double> QGoal { get; set; }

        [JsonProperty("status")]
        public RobotResultStatusEnum Status { get; set; }

        /// <summary>
        /// Joint waypoints of a preview [rad], for display
        /// </summary>
        [JsonProperty("waypoints", NullValueHandling = NullValueHandling.Ignore)]
        public List<List<double>> Waypoints { get; set; }
    }

    /// <summary>
    /// robot:description: sent on joining and when the robot (re)connects
    /// </summary>
    public partial class RobotDescriptionOut
    {
        [JsonProperty("baseFrame")]
        public string BaseFrame { get; set; }

        /// <summary>
        /// move.joints, move.joint_path, move.pose, move.linear, move.pose_path, preview, jog.joint,
        /// jog.cartesian, elbow, recover, gripper
        /// </summary>
        [JsonProperty("capabilities")]
        public List<string> Capabilities { get; set; }

        [JsonProperty("dof")]
        public double Dof { get; set; }

        /// <summary>
        /// Maximum joint speeds [rad/s]
        /// </summary>
        [JsonProperty("dqMax")]
        public List<double> DqMax { get; set; }

        /// <summary>
        /// Gripper opening [m]; absent without a gripper
        /// </summary>
        [JsonProperty("gripperMaxWidth", NullValueHandling = NullValueHandling.Ignore)]
        public double? GripperMaxWidth { get; set; }

        [JsonProperty("jointNames")]
        public List<string> JointNames { get; set; }

        /// <summary>
        /// Fraction of the robot's dynamics that speed 1 corresponds to
        /// </summary>
        [JsonProperty("maxDynamicsFactor")]
        public double MaxDynamicsFactor { get; set; }

        /// <summary>
        /// e.g. franka_research_3, universal_robots_ur
        /// </summary>
        [JsonProperty("model")]
        public string Model { get; set; }

        [JsonProperty("qMax")]
        public List<double> QMax { get; set; }

        /// <summary>
        /// Operating range [rad]
        /// </summary>
        [JsonProperty("qMin")]
        public List<double> QMin { get; set; }

        /// <summary>
        /// Simulated, but run under the physical session's settings: show and treat it like a
        /// physical session. Absent = false
        /// </summary>
        [JsonProperty("rehearsal", NullValueHandling = NullValueHandling.Ignore)]
        public bool? Rehearsal { get; set; }

        [JsonProperty("sessionKind")]
        public RobotSessionKindEnum SessionKind { get; set; }

        [JsonProperty("tcpFrame")]
        public string TcpFrame { get; set; }
    }

    /// <summary>
    /// robot:state: about 25 times per second
    /// </summary>
    public partial class RobotStateOut
    {
        /// <summary>
        /// Id of the running command
        /// </summary>
        [JsonProperty("activeCommand", NullValueHandling = NullValueHandling.Ignore)]
        public string ActiveCommand { get; set; }

        /// <summary>
        /// Joint velocities [rad/s]
        /// </summary>
        [JsonProperty("dq")]
        public List<double> Dq { get; set; }

        /// <summary>
        /// Robot error, written for people
        /// </summary>
        [JsonProperty("error", NullValueHandling = NullValueHandling.Ignore)]
        public string Error { get; set; }

        [JsonProperty("gripperGrasped", NullValueHandling = NullValueHandling.Ignore)]
        public bool? GripperGrasped { get; set; }

        /// <summary>
        /// Gripper opening [m]; absent without a gripper
        /// </summary>
        [JsonProperty("gripperWidth", NullValueHandling = NullValueHandling.Ignore)]
        public double? GripperWidth { get; set; }

        /// <summary>
        /// idle, moving, jogging, error, guiding, user_stopped, disconnected
        /// </summary>
        [JsonProperty("mode")]
        public string Mode { get; set; }

        /// <summary>
        /// Joint positions [rad]
        /// </summary>
        [JsonProperty("q")]
        public List<double> Q { get; set; }

        /// <summary>
        /// TCP orientation quaternion [x, y, z, w]
        /// </summary>
        [JsonProperty("tcpOrientation")]
        public List<double> TcpOrientation { get; set; }

        /// <summary>
        /// TCP position [x, y, z] in m
        /// </summary>
        [JsonProperty("tcpPosition")]
        public List<double> TcpPosition { get; set; }
    }

    /// <summary>
    /// joints: q. joint_path: waypoints. pose: position + orientation, any path. linear:
    /// position + orientation, straight TCP line. pose_path: poses, visited in order (capability
    /// move.pose_path).
    /// </summary>
    public enum RobotTargetKindEnum { JointPath, Joints, Linear, Pose, PosePath };

    /// <summary>
    /// joint: joint velocities. cartesian: TCP twist in the base frame
    /// </summary>
    public enum RobotJogModeEnum { Cartesian, Joint };

    public enum RobotGripperActionEnum { Grasp, Home, Move, Open };

    public enum RobotCommandEnum { Gripper, Jog, Move, Preview, Recover };

    public enum RobotResultStatusEnum { Aborted, Accepted, Preempted, Rejected, Succeeded };

    public enum RobotSessionKindEnum { Physical, Simulated };

    internal static class Converter
    {
        public static readonly JsonSerializerSettings Settings = new JsonSerializerSettings
        {
            MetadataPropertyHandling = MetadataPropertyHandling.Ignore,
            DateParseHandling = DateParseHandling.None,
            Converters =
            {
                RobotTargetKindEnumConverter.Singleton,
                RobotJogModeEnumConverter.Singleton,
                RobotGripperActionEnumConverter.Singleton,
                RobotCommandEnumConverter.Singleton,
                RobotResultStatusEnumConverter.Singleton,
                RobotSessionKindEnumConverter.Singleton,
                new IsoDateTimeConverter { DateTimeStyles = DateTimeStyles.AssumeUniversal }
            },
        };
    }

    internal class RobotTargetKindEnumConverter : JsonConverter
    {
        public override bool CanConvert(Type t) => t == typeof(RobotTargetKindEnum) || t == typeof(RobotTargetKindEnum?);

        public override object ReadJson(JsonReader reader, Type t, object existingValue, JsonSerializer serializer)
        {
            if (reader.TokenType == JsonToken.Null) return null;
            var value = serializer.Deserialize<string>(reader);
            switch (value)
            {
                case "joint_path":
                    return RobotTargetKindEnum.JointPath;
                case "joints":
                    return RobotTargetKindEnum.Joints;
                case "linear":
                    return RobotTargetKindEnum.Linear;
                case "pose":
                    return RobotTargetKindEnum.Pose;
                case "pose_path":
                    return RobotTargetKindEnum.PosePath;
            }
            throw new Exception("Cannot unmarshal type RobotTargetKindEnum");
        }

        public override void WriteJson(JsonWriter writer, object untypedValue, JsonSerializer serializer)
        {
            if (untypedValue == null)
            {
                serializer.Serialize(writer, null);
                return;
            }
            var value = (RobotTargetKindEnum)untypedValue;
            switch (value)
            {
                case RobotTargetKindEnum.JointPath:
                    serializer.Serialize(writer, "joint_path");
                    return;
                case RobotTargetKindEnum.Joints:
                    serializer.Serialize(writer, "joints");
                    return;
                case RobotTargetKindEnum.Linear:
                    serializer.Serialize(writer, "linear");
                    return;
                case RobotTargetKindEnum.Pose:
                    serializer.Serialize(writer, "pose");
                    return;
                case RobotTargetKindEnum.PosePath:
                    serializer.Serialize(writer, "pose_path");
                    return;
            }
            throw new Exception("Cannot marshal type RobotTargetKindEnum");
        }

        public static readonly RobotTargetKindEnumConverter Singleton = new RobotTargetKindEnumConverter();
    }

    internal class RobotJogModeEnumConverter : JsonConverter
    {
        public override bool CanConvert(Type t) => t == typeof(RobotJogModeEnum) || t == typeof(RobotJogModeEnum?);

        public override object ReadJson(JsonReader reader, Type t, object existingValue, JsonSerializer serializer)
        {
            if (reader.TokenType == JsonToken.Null) return null;
            var value = serializer.Deserialize<string>(reader);
            switch (value)
            {
                case "cartesian":
                    return RobotJogModeEnum.Cartesian;
                case "joint":
                    return RobotJogModeEnum.Joint;
            }
            throw new Exception("Cannot unmarshal type RobotJogModeEnum");
        }

        public override void WriteJson(JsonWriter writer, object untypedValue, JsonSerializer serializer)
        {
            if (untypedValue == null)
            {
                serializer.Serialize(writer, null);
                return;
            }
            var value = (RobotJogModeEnum)untypedValue;
            switch (value)
            {
                case RobotJogModeEnum.Cartesian:
                    serializer.Serialize(writer, "cartesian");
                    return;
                case RobotJogModeEnum.Joint:
                    serializer.Serialize(writer, "joint");
                    return;
            }
            throw new Exception("Cannot marshal type RobotJogModeEnum");
        }

        public static readonly RobotJogModeEnumConverter Singleton = new RobotJogModeEnumConverter();
    }

    internal class RobotGripperActionEnumConverter : JsonConverter
    {
        public override bool CanConvert(Type t) => t == typeof(RobotGripperActionEnum) || t == typeof(RobotGripperActionEnum?);

        public override object ReadJson(JsonReader reader, Type t, object existingValue, JsonSerializer serializer)
        {
            if (reader.TokenType == JsonToken.Null) return null;
            var value = serializer.Deserialize<string>(reader);
            switch (value)
            {
                case "grasp":
                    return RobotGripperActionEnum.Grasp;
                case "home":
                    return RobotGripperActionEnum.Home;
                case "move":
                    return RobotGripperActionEnum.Move;
                case "open":
                    return RobotGripperActionEnum.Open;
            }
            throw new Exception("Cannot unmarshal type RobotGripperActionEnum");
        }

        public override void WriteJson(JsonWriter writer, object untypedValue, JsonSerializer serializer)
        {
            if (untypedValue == null)
            {
                serializer.Serialize(writer, null);
                return;
            }
            var value = (RobotGripperActionEnum)untypedValue;
            switch (value)
            {
                case RobotGripperActionEnum.Grasp:
                    serializer.Serialize(writer, "grasp");
                    return;
                case RobotGripperActionEnum.Home:
                    serializer.Serialize(writer, "home");
                    return;
                case RobotGripperActionEnum.Move:
                    serializer.Serialize(writer, "move");
                    return;
                case RobotGripperActionEnum.Open:
                    serializer.Serialize(writer, "open");
                    return;
            }
            throw new Exception("Cannot marshal type RobotGripperActionEnum");
        }

        public static readonly RobotGripperActionEnumConverter Singleton = new RobotGripperActionEnumConverter();
    }

    internal class RobotCommandEnumConverter : JsonConverter
    {
        public override bool CanConvert(Type t) => t == typeof(RobotCommandEnum) || t == typeof(RobotCommandEnum?);

        public override object ReadJson(JsonReader reader, Type t, object existingValue, JsonSerializer serializer)
        {
            if (reader.TokenType == JsonToken.Null) return null;
            var value = serializer.Deserialize<string>(reader);
            switch (value)
            {
                case "gripper":
                    return RobotCommandEnum.Gripper;
                case "jog":
                    return RobotCommandEnum.Jog;
                case "move":
                    return RobotCommandEnum.Move;
                case "preview":
                    return RobotCommandEnum.Preview;
                case "recover":
                    return RobotCommandEnum.Recover;
            }
            throw new Exception("Cannot unmarshal type RobotCommandEnum");
        }

        public override void WriteJson(JsonWriter writer, object untypedValue, JsonSerializer serializer)
        {
            if (untypedValue == null)
            {
                serializer.Serialize(writer, null);
                return;
            }
            var value = (RobotCommandEnum)untypedValue;
            switch (value)
            {
                case RobotCommandEnum.Gripper:
                    serializer.Serialize(writer, "gripper");
                    return;
                case RobotCommandEnum.Jog:
                    serializer.Serialize(writer, "jog");
                    return;
                case RobotCommandEnum.Move:
                    serializer.Serialize(writer, "move");
                    return;
                case RobotCommandEnum.Preview:
                    serializer.Serialize(writer, "preview");
                    return;
                case RobotCommandEnum.Recover:
                    serializer.Serialize(writer, "recover");
                    return;
            }
            throw new Exception("Cannot marshal type RobotCommandEnum");
        }

        public static readonly RobotCommandEnumConverter Singleton = new RobotCommandEnumConverter();
    }

    internal class RobotResultStatusEnumConverter : JsonConverter
    {
        public override bool CanConvert(Type t) => t == typeof(RobotResultStatusEnum) || t == typeof(RobotResultStatusEnum?);

        public override object ReadJson(JsonReader reader, Type t, object existingValue, JsonSerializer serializer)
        {
            if (reader.TokenType == JsonToken.Null) return null;
            var value = serializer.Deserialize<string>(reader);
            switch (value)
            {
                case "aborted":
                    return RobotResultStatusEnum.Aborted;
                case "accepted":
                    return RobotResultStatusEnum.Accepted;
                case "preempted":
                    return RobotResultStatusEnum.Preempted;
                case "rejected":
                    return RobotResultStatusEnum.Rejected;
                case "succeeded":
                    return RobotResultStatusEnum.Succeeded;
            }
            throw new Exception("Cannot unmarshal type RobotResultStatusEnum");
        }

        public override void WriteJson(JsonWriter writer, object untypedValue, JsonSerializer serializer)
        {
            if (untypedValue == null)
            {
                serializer.Serialize(writer, null);
                return;
            }
            var value = (RobotResultStatusEnum)untypedValue;
            switch (value)
            {
                case RobotResultStatusEnum.Aborted:
                    serializer.Serialize(writer, "aborted");
                    return;
                case RobotResultStatusEnum.Accepted:
                    serializer.Serialize(writer, "accepted");
                    return;
                case RobotResultStatusEnum.Preempted:
                    serializer.Serialize(writer, "preempted");
                    return;
                case RobotResultStatusEnum.Rejected:
                    serializer.Serialize(writer, "rejected");
                    return;
                case RobotResultStatusEnum.Succeeded:
                    serializer.Serialize(writer, "succeeded");
                    return;
            }
            throw new Exception("Cannot marshal type RobotResultStatusEnum");
        }

        public static readonly RobotResultStatusEnumConverter Singleton = new RobotResultStatusEnumConverter();
    }

    internal class RobotSessionKindEnumConverter : JsonConverter
    {
        public override bool CanConvert(Type t) => t == typeof(RobotSessionKindEnum) || t == typeof(RobotSessionKindEnum?);

        public override object ReadJson(JsonReader reader, Type t, object existingValue, JsonSerializer serializer)
        {
            if (reader.TokenType == JsonToken.Null) return null;
            var value = serializer.Deserialize<string>(reader);
            switch (value)
            {
                case "physical":
                    return RobotSessionKindEnum.Physical;
                case "simulated":
                    return RobotSessionKindEnum.Simulated;
            }
            throw new Exception("Cannot unmarshal type RobotSessionKindEnum");
        }

        public override void WriteJson(JsonWriter writer, object untypedValue, JsonSerializer serializer)
        {
            if (untypedValue == null)
            {
                serializer.Serialize(writer, null);
                return;
            }
            var value = (RobotSessionKindEnum)untypedValue;
            switch (value)
            {
                case RobotSessionKindEnum.Physical:
                    serializer.Serialize(writer, "physical");
                    return;
                case RobotSessionKindEnum.Simulated:
                    serializer.Serialize(writer, "simulated");
                    return;
            }
            throw new Exception("Cannot marshal type RobotSessionKindEnum");
        }

        public static readonly RobotSessionKindEnumConverter Singleton = new RobotSessionKindEnumConverter();
    }
}
