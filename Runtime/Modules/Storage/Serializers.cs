using System;
using System.IO;
using System.Text;
using System.Xml.Serialization;
using GameCore.Abstractions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace GameCore.Storage
{
    public sealed class NewtonsoftJsonSerializer : ISerializer
    {
        private readonly JsonSerializerSettings _settings;

        public StorageFormat Format => StorageFormat.Json;

        public NewtonsoftJsonSerializer(JsonSerializerSettings settings = null)
        {
            _settings = settings ?? CreateDefaultUnitySettings();
        }

        public byte[] Serialize<T>(T data)
        {
            string json = JsonConvert.SerializeObject(data, _settings);
            return Encoding.UTF8.GetBytes(json);
        }

        public T Deserialize<T>(byte[] bytes)
        {
            string json = Encoding.UTF8.GetString(bytes);
            return JsonConvert.DeserializeObject<T>(json, _settings);
        }

        public static JsonSerializerSettings CreateDefaultUnitySettings()
        {
            return new JsonSerializerSettings
            {
                Formatting = Formatting.Indented,
                NullValueHandling = NullValueHandling.Ignore,
                ReferenceLoopHandling = ReferenceLoopHandling.Ignore,
                Converters =
                {
                    new Vector2JsonConverter(),
                    new Vector3JsonConverter(),
                    new QuaternionJsonConverter(),
                    new ColorJsonConverter()
                }
            };
        }

        private sealed class Vector2JsonConverter : JsonConverter<Vector2>
        {
            public override void WriteJson(JsonWriter w, Vector2 v, JsonSerializer s)
            {
                w.WriteStartObject();
                w.WritePropertyName("x"); w.WriteValue(v.x);
                w.WritePropertyName("y"); w.WriteValue(v.y);
                w.WriteEndObject();
            }

            public override Vector2 ReadJson(JsonReader r, Type t, Vector2 existing, bool hasExisting, JsonSerializer s)
            {
                var obj = JObject.Load(r);
                return new Vector2(obj.Value<float>("x"), obj.Value<float>("y"));
            }
        }

        private sealed class Vector3JsonConverter : JsonConverter<Vector3>
        {
            public override void WriteJson(JsonWriter w, Vector3 v, JsonSerializer s)
            {
                w.WriteStartObject();
                w.WritePropertyName("x"); w.WriteValue(v.x);
                w.WritePropertyName("y"); w.WriteValue(v.y);
                w.WritePropertyName("z"); w.WriteValue(v.z);
                w.WriteEndObject();
            }

            public override Vector3 ReadJson(JsonReader r, Type t, Vector3 existing, bool hasExisting, JsonSerializer s)
            {
                var obj = JObject.Load(r);
                return new Vector3(obj.Value<float>("x"), obj.Value<float>("y"), obj.Value<float>("z"));
            }
        }

        private sealed class QuaternionJsonConverter : JsonConverter<Quaternion>
        {
            public override void WriteJson(JsonWriter w, Quaternion q, JsonSerializer s)
            {
                w.WriteStartObject();
                w.WritePropertyName("x"); w.WriteValue(q.x);
                w.WritePropertyName("y"); w.WriteValue(q.y);
                w.WritePropertyName("z"); w.WriteValue(q.z);
                w.WritePropertyName("w"); w.WriteValue(q.w);
                w.WriteEndObject();
            }

            public override Quaternion ReadJson(JsonReader r, Type t, Quaternion existing, bool hasExisting, JsonSerializer s)
            {
                var obj = JObject.Load(r);
                return new Quaternion(obj.Value<float>("x"), obj.Value<float>("y"), obj.Value<float>("z"), obj.Value<float>("w"));
            }
        }

        private sealed class ColorJsonConverter : JsonConverter<Color>
        {
            public override void WriteJson(JsonWriter w, Color c, JsonSerializer s)
            {
                w.WriteStartObject();
                w.WritePropertyName("r"); w.WriteValue(c.r);
                w.WritePropertyName("g"); w.WriteValue(c.g);
                w.WritePropertyName("b"); w.WriteValue(c.b);
                w.WritePropertyName("a"); w.WriteValue(c.a);
                w.WriteEndObject();
            }

            public override Color ReadJson(JsonReader r, Type t, Color existing, bool hasExisting, JsonSerializer s)
            {
                var obj = JObject.Load(r);
                return new Color(obj.Value<float>("r"), obj.Value<float>("g"), obj.Value<float>("b"), obj.Value<float>("a"));
            }
        }
    }

    public sealed class XmlDataSerializer : ISerializer
    {
        public StorageFormat Format => StorageFormat.Xml;

        public byte[] Serialize<T>(T data)
        {
            var serializer = new XmlSerializer(typeof(T));
            using var ms = new MemoryStream();
            serializer.Serialize(ms, data);
            return ms.ToArray();
        }

        public T Deserialize<T>(byte[] bytes)
        {
            var serializer = new XmlSerializer(typeof(T));
            using var ms = new MemoryStream(bytes);
            return (T)serializer.Deserialize(ms);
        }
    }

    public sealed class RawTextSerializer : ISerializer
    {
        public StorageFormat Format => StorageFormat.RawText;

        public byte[] Serialize<T>(T data)
        {
            if (data is byte[] rawBytes) return rawBytes;
            if (data is string[] lines) return Encoding.UTF8.GetBytes(string.Join("\n", lines));
            return Encoding.UTF8.GetBytes(data?.ToString() ?? string.Empty);
        }

        public T Deserialize<T>(byte[] bytes)
        {
            if (typeof(T) == typeof(byte[]))
                return (T)(object)bytes;

            string text = Encoding.UTF8.GetString(bytes);
            if (typeof(T) == typeof(string))
                return (T)(object)text;

            if (typeof(T) == typeof(string[]))
                return (T)(object)text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);

            return (T)Convert.ChangeType(text, typeof(T));
        }
    }

    /// <summary>
    /// Built-in binary serializer: zero-overhead pass-through for byte[], and compact UTF-8 JSON binary for arbitrary objects.
    /// </summary>
    public sealed class BinaryDataSerializer : ISerializer
    {
        private readonly JsonSerializerSettings _compactSettings;

        public StorageFormat Format => StorageFormat.Binary;

        public BinaryDataSerializer()
        {
            _compactSettings = NewtonsoftJsonSerializer.CreateDefaultUnitySettings();
            _compactSettings.Formatting = Formatting.None;
        }

        public byte[] Serialize<T>(T data)
        {
            if (data is byte[] raw) return raw;
            string compactJson = JsonConvert.SerializeObject(data, _compactSettings);
            return Encoding.UTF8.GetBytes(compactJson);
        }

        public T Deserialize<T>(byte[] bytes)
        {
            if (typeof(T) == typeof(byte[]))
                return (T)(object)bytes;
            string compactJson = Encoding.UTF8.GetString(bytes);
            return JsonConvert.DeserializeObject<T>(compactJson, _compactSettings);
        }
    }
}
