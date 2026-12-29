namespace Schema.Socket.Index
{
    using System;
    using System.Collections.Generic;

    using System.Globalization;
    using Newtonsoft.Json;
    using Newtonsoft.Json.Converters;

    /// <summary>
    /// Information about all the robot sessions currently available
    /// </summary>
    public partial class SessionsOut
    {
        /// <summary>
        /// the capacity for new virtual robots
        /// </summary>
        [JsonProperty("capacity")]
        public double Capacity { get; set; }

        /// <summary>
        /// The available virtual robot sessions
        /// </summary>
        [JsonProperty("sessions")]
        public List<RobotSession> Sessions { get; set; }
    }

    /// <summary>
    /// Information about a robot session
    /// </summary>
    public partial class RobotSession
    {
        /// <summary>
        /// The address of the robot
        /// </summary>
        [JsonProperty("address")]
        public string Address { get; set; }

        /// <summary>
        /// The robot model, the same string as RobotDescription.model (e.g. universal_robots_ur,
        /// franka_research_3)
        /// </summary>
        [JsonProperty("model", NullValueHandling = NullValueHandling.Ignore)]
        public string Model { get; set; }

        /// <summary>
        /// The name of the robot
        /// </summary>
        [JsonProperty("name")]
        public string Name { get; set; }

        /// <summary>
        /// The session type
        /// </summary>
        [JsonProperty("type")]
        public SessionTypeEnum Type { get; set; }

        /// <summary>
        /// The names of users in the session
        /// </summary>
        [JsonProperty("users")]
        public List<string> Users { get; set; }
    }

    /// <summary>
    /// virtual:robot: start a virtual robot of the given model, one per request (like 'virtual',
    /// which starts a UR)
    /// </summary>
    public partial class VirtualRobotIn
    {
        /// <summary>
        /// The robot model
        /// </summary>
        [JsonProperty("model")]
        public VirtualRobotModelEnum Model { get; set; }

        /// <summary>
        /// The session type
        /// </summary>
        [JsonProperty("type")]
        public SessionTypeEnum Type { get; set; }
    }

    /// <summary>
    /// Join Session Payload.
    /// </summary>
    public partial class JoinSessionOut
    {
        /// <summary>
        /// The address of the socket namespace this session runs on.
        /// </summary>
        [JsonProperty("robot")]
        public RobotInfo Robot { get; set; }

        /// <summary>
        /// The token needed to join the session.
        /// </summary>
        [JsonProperty("token")]
        public string Token { get; set; }
    }

    /// <summary>
    /// Information about a real robot
    ///
    /// The address of the socket namespace this session runs on.
    /// </summary>
    public partial class RobotInfo
    {
        /// <summary>
        /// The address of the robot
        /// </summary>
        [JsonProperty("address")]
        public string Address { get; set; }

        /// <summary>
        /// The robot model, the same string as RobotDescription.model (e.g. universal_robots_ur,
        /// franka_research_3)
        /// </summary>
        [JsonProperty("model", NullValueHandling = NullValueHandling.Ignore)]
        public string Model { get; set; }

        /// <summary>
        /// The name of the robot
        /// </summary>
        [JsonProperty("name")]
        public string Name { get; set; }
    }

    /// <summary>
    /// The user's approved bookings of real robots that are running now or start within 15
    /// minutes
    /// </summary>
    public partial class BookingsOut
    {
        [JsonProperty("bookings")]
        public List<Booking> Bookings { get; set; }
    }

    /// <summary>
    /// An approved booking of a real robot for the user, running now or starting soon
    /// </summary>
    public partial class Booking
    {
        /// <summary>
        /// Whether `real` can join it now: the session has started and the robot is connected and
        /// activated by a teacher
        /// </summary>
        [JsonProperty("available")]
        public bool Available { get; set; }

        /// <summary>
        /// When the session ends (ISO 8601, UTC)
        /// </summary>
        [JsonProperty("end")]
        public string End { get; set; }

        /// <summary>
        /// The robot model, the same string as RobotDescription.model
        /// </summary>
        [JsonProperty("model", NullValueHandling = NullValueHandling.Ignore)]
        public string Model { get; set; }

        /// <summary>
        /// The name of the robot, to pass to `real`
        /// </summary>
        [JsonProperty("robot")]
        public string Robot { get; set; }

        /// <summary>
        /// When the session starts (ISO 8601, UTC)
        /// </summary>
        [JsonProperty("start")]
        public string Start { get; set; }
    }

    /// <summary>
    /// The session type
    /// </summary>
    public enum SessionTypeEnum { Exercises, Sandbox };

    /// <summary>
    /// The robot model of a virtual robot (the same string as RobotDescription.model)
    ///
    /// The robot model
    /// </summary>
    public enum VirtualRobotModelEnum { FrankaResearch3, UniversalRobotsUr };

    internal static class Converter
    {
        public static readonly JsonSerializerSettings Settings = new JsonSerializerSettings
        {
            MetadataPropertyHandling = MetadataPropertyHandling.Ignore,
            DateParseHandling = DateParseHandling.None,
            Converters =
            {
                SessionTypeEnumConverter.Singleton,
                VirtualRobotModelEnumConverter.Singleton,
                new IsoDateTimeConverter { DateTimeStyles = DateTimeStyles.AssumeUniversal }
            },
        };
    }

    internal class SessionTypeEnumConverter : JsonConverter
    {
        public override bool CanConvert(Type t) => t == typeof(SessionTypeEnum) || t == typeof(SessionTypeEnum?);

        public override object ReadJson(JsonReader reader, Type t, object existingValue, JsonSerializer serializer)
        {
            if (reader.TokenType == JsonToken.Null) return null;
            var value = serializer.Deserialize<string>(reader);
            switch (value)
            {
                case "exercises":
                    return SessionTypeEnum.Exercises;
                case "sandbox":
                    return SessionTypeEnum.Sandbox;
            }
            throw new Exception("Cannot unmarshal type SessionTypeEnum");
        }

        public override void WriteJson(JsonWriter writer, object untypedValue, JsonSerializer serializer)
        {
            if (untypedValue == null)
            {
                serializer.Serialize(writer, null);
                return;
            }
            var value = (SessionTypeEnum)untypedValue;
            switch (value)
            {
                case SessionTypeEnum.Exercises:
                    serializer.Serialize(writer, "exercises");
                    return;
                case SessionTypeEnum.Sandbox:
                    serializer.Serialize(writer, "sandbox");
                    return;
            }
            throw new Exception("Cannot marshal type SessionTypeEnum");
        }

        public static readonly SessionTypeEnumConverter Singleton = new SessionTypeEnumConverter();
    }

    internal class VirtualRobotModelEnumConverter : JsonConverter
    {
        public override bool CanConvert(Type t) => t == typeof(VirtualRobotModelEnum) || t == typeof(VirtualRobotModelEnum?);

        public override object ReadJson(JsonReader reader, Type t, object existingValue, JsonSerializer serializer)
        {
            if (reader.TokenType == JsonToken.Null) return null;
            var value = serializer.Deserialize<string>(reader);
            switch (value)
            {
                case "franka_research_3":
                    return VirtualRobotModelEnum.FrankaResearch3;
                case "universal_robots_ur":
                    return VirtualRobotModelEnum.UniversalRobotsUr;
            }
            throw new Exception("Cannot unmarshal type VirtualRobotModelEnum");
        }

        public override void WriteJson(JsonWriter writer, object untypedValue, JsonSerializer serializer)
        {
            if (untypedValue == null)
            {
                serializer.Serialize(writer, null);
                return;
            }
            var value = (VirtualRobotModelEnum)untypedValue;
            switch (value)
            {
                case VirtualRobotModelEnum.FrankaResearch3:
                    serializer.Serialize(writer, "franka_research_3");
                    return;
                case VirtualRobotModelEnum.UniversalRobotsUr:
                    serializer.Serialize(writer, "universal_robots_ur");
                    return;
            }
            throw new Exception("Cannot marshal type VirtualRobotModelEnum");
        }

        public static readonly VirtualRobotModelEnumConverter Singleton = new VirtualRobotModelEnumConverter();
    }
}
