#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using GameCore.Kernel;
using UnityEditor;
using UnityEngine;

namespace GameCore.Editor.Dashboard.Tabs
{
    /// <summary>
    /// EventBus tool. "Monitor" counts and logs every publish while playing, "Subscribers" shows who listens to what
    /// (and the last sticky value), "Catalog" lists every IEvent struct, opens its script, publishes test events and creates new events.
    /// </summary>
    public sealed class EventsDashboardTab : IGameCoreDashboardTab, IGameCoreFillTab
    {
        private const string Prefs = "GameCore.Events.";
        private const int LogCapacity = 500;
        private const int MaxNewFields = 6;
        private const float LogRowHeight = 18f;

        private static readonly string[] FieldTypeNames = { "int", "float", "bool", "string", "Vector3", "GameObject" };
        private static readonly HashSet<string> UnityTypeNames = new HashSet<string>
            { "Vector2", "Vector3", "Vector4", "Quaternion", "Color", "GameObject", "Transform", "Sprite", "AudioClip" };
        private static readonly HashSet<string> Keywords = new HashSet<string>
        {
            "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked", "class", "const", "continue", "decimal",
            "default", "delegate", "do", "double", "else", "enum", "event", "explicit", "extern", "false", "finally", "fixed", "float", "for",
            "foreach", "goto", "if", "implicit", "in", "int", "interface", "internal", "is", "lock", "long", "namespace", "new", "null", "object",
            "operator", "out", "override", "params", "private", "protected", "public", "readonly", "ref", "return", "sbyte", "sealed", "short",
            "sizeof", "stackalloc", "static", "string", "struct", "switch", "this", "throw", "true", "try", "typeof", "uint", "ulong", "unchecked",
            "unsafe", "ushort", "using", "virtual", "void", "volatile", "while"
        };

        private sealed class ScriptRef
        {
            public MonoScript Script;
            public int Line;
            public int State; // 0 = not searched, 1 = found, 2 = not found by file name (deep search on demand), 3 = not found
        }

        private sealed class EventTypeInfo
        {
            public Type Type;
            public string Name;
            public string Namespace;
            public string Assembly;
            public string Fields;
            public List<KeyValuePair<string, Type>> Members;
            public ScriptRef Script;
        }

        private sealed class Counter
        {
            public Type Type;
            public string Name;
            public int Count;
            public int Pending;
            public float Rate;
            public double LastTime;
            public int FirstFrame;
        }

        private struct LogEntry
        {
            public int Frame;
            public float Time;
            public Type Type;
        }

        private struct ChannelRow
        {
            public EventBus Bus;
            public int BusIndex;
            public EventChannelDebugInfo Info;
        }

        private struct TreeRow
        {
            public int Channel;
            public int Handler; // -1 = the event type row
        }

        private sealed class HandlerInfo
        {
            public string Label;
            public string OwnerName;
            public UnityEngine.Object Owner;
            public bool HasUnityOwner;
        }

        // ---- shared
        private readonly List<EventTypeInfo> _types = new List<EventTypeInfo>();
        private readonly Dictionary<Type, EventTypeInfo> _typeLookup = new Dictionary<Type, EventTypeInfo>();
        private string[] _typeNames = new string[0];
        private int _section = 2; // 0 monitor, 1 subscribers, 2 catalog
        private string _search = "";
        private string _status = "";
        private MessageType _statusType = MessageType.None;
        private int _scriptBudget;

        // ---- monitor
        private readonly Dictionary<Type, Counter> _counters = new Dictionary<Type, Counter>(64);
        private readonly List<Counter> _counterList = new List<Counter>(64);
        private readonly List<Counter> _monitorView = new List<Counter>(64);
        private readonly LogEntry[] _log = new LogEntry[LogCapacity];
        private readonly List<LogEntry> _logView = new List<LogEntry>(LogCapacity);
        private readonly Comparison<Counter> _monitorComparison;
        private int _logHead;
        private int _logCount;
        private int _total;
        private float _totalRate;
        private double _lastRateTime;
        private double _playStartTime;
        private bool _hooked;
        private bool _recording = true;
        private bool _logPaused;
        private bool _monitorHasData;
        private Type _logFilter;
        private int _monitorSort = 1;
        private bool _monitorAscending;
        private float _logHeight = 170f;
        private float _logViewHeight = 170f;
        private int _logFirst, _logLast;
        private bool _draggingLog;
        private Vector2 _monitorScroll;
        private Vector2 _logScroll;

        // ---- subscribers
        private readonly SplitState _subSplit = new SplitState(360f) { MinLeft = 240f, MinRight = 240f };
        private readonly List<EventBus> _buses = new List<EventBus>();
        private readonly List<ChannelRow> _channels = new List<ChannelRow>();
        private readonly List<ChannelRow> _shown = new List<ChannelRow>();
        private readonly List<TreeRow> _tree = new List<TreeRow>();
        private readonly List<EventChannelDebugInfo> _scratch = new List<EventChannelDebugInfo>();
        private readonly HashSet<Type> _collapsed = new HashSet<Type>();
        private readonly Dictionary<Delegate, HandlerInfo> _handlerCache = new Dictionary<Delegate, HandlerInfo>();
        private readonly List<KeyValuePair<string, object>> _detailMembers = new List<KeyValuePair<string, object>>();
        private string _subsProblem;
        private string _otherBusType;
        private bool _subsDirty = true;
        private bool _autoRefresh = true;
        private bool _hideEmpty;
        private Type _selectedType;
        private EventBus _selectedBus;
        private bool _detailValid;
        private ChannelRow _detail;
        private Vector2 _treeScroll;
        private Vector2 _detailScroll;

        // ---- catalog
        private readonly List<EventTypeInfo> _catalogView = new List<EventTypeInfo>();
        private int _catalogSort;
        private bool _catalogAscending = true;
        private Type _catalogSelected;
        private Vector2 _catalogScroll;

        // ---- test publisher
        private static readonly Dictionary<Type, Dictionary<string, object>> s_publisherValues = new Dictionary<Type, Dictionary<string, object>>();
        private static readonly Dictionary<Type, ScriptRef> s_scripts = new Dictionary<Type, ScriptRef>();
        private Type _pubType;
        private Type _pendingPubType;
        private bool _hasPendingPubType;
        private bool _pubOpen = true;
        private bool _pubSticky;

        // ---- new event form
        private bool _newOpen;
        private string _newName = "";
        private string _newNamespace = "";
        private string _newFolder = "Assets/Scripts/Events";
        private readonly int[] _newFieldTypes = new int[MaxNewFields];
        private readonly string[] _newFieldNames = { "", "", "", "", "", "" };

        private static GUIStyle s_boldRow;
        private static GUIStyle BoldRow => s_boldRow ??= new GUIStyle(GameCoreEditorUI.RowLabel) { fontStyle = FontStyle.Bold };

        public string Id => "core.events";
        public string Title => "Events";
        public GameCoreDashboardCategory Category => GameCoreDashboardCategory.Core;
        public int Order => 33;
        public string BadgeText => Application.isPlaying && _total > 0 ? _total.ToString() : "";

        public EventsDashboardTab()
        {
            _monitorComparison = CompareCounters;
        }

        // ================================================================ lifecycle

        public void OnEnable()
        {
            LoadTypes();
            int saved = SessionState.GetInt(Prefs + "Section", -1);
            _section = saved >= 0 && saved <= 2 ? saved : (Application.isPlaying ? 0 : 2);
            _pubOpen = SessionState.GetBool(Prefs + "PublisherOpen", true);
            _logHeight = EditorPrefs.GetFloat(Prefs + "LogHeight", 170f);
            _subSplit.LeftWidth = EditorPrefs.GetFloat(Prefs + "SubscriberSplit", 360f);
            _autoRefresh = EditorPrefs.GetBool(Prefs + "AutoRefresh", true);
            _hideEmpty = EditorPrefs.GetBool(Prefs + "HideEmpty", false);
            _newNamespace = EditorPrefs.GetString(Prefs + "NewNamespace", EditorSettings.projectGenerationRootNamespace ?? "");
            _newFolder = EditorPrefs.GetString(Prefs + "NewFolder", "Assets/Scripts/Events");
            _lastRateTime = EditorApplication.timeSinceStartup;
            _playStartTime = EditorApplication.timeSinceStartup;

            EditorApplication.playModeStateChanged += OnPlayModeChanged;
            if (!_hooked)
            {
                EventBus.OnGlobalEventPublished += OnPublished;
                _hooked = true;
            }
        }

        public void OnDisable()
        {
            EditorApplication.playModeStateChanged -= OnPlayModeChanged;
            if (_hooked)
            {
                EventBus.OnGlobalEventPublished -= OnPublished;
                _hooked = false;
            }
            SavePrefs();
            _buses.Clear();
            _channels.Clear();
            _shown.Clear();
            _handlerCache.Clear();
            _detailMembers.Clear();
            _selectedBus = null;
        }

        public void OnInspectorUpdate()
        {
            double now = EditorApplication.timeSinceStartup;
            double elapsed = now - _lastRateTime;
            if (elapsed >= 1.0)
            {
                float total = 0f;
                for (int i = 0; i < _counterList.Count; i++)
                {
                    Counter c = _counterList[i];
                    c.Rate = (float)(c.Pending / elapsed);
                    c.Pending = 0;
                    total += c.Rate;
                }
                _totalRate = total;
                _lastRateTime = now;
            }

            if (_section == 1 && _autoRefresh && Application.isPlaying)
                RefreshSubscribers();
        }

        private void SavePrefs()
        {
            SessionState.SetInt(Prefs + "Section", _section);
            SessionState.SetBool(Prefs + "PublisherOpen", _pubOpen);
            EditorPrefs.SetFloat(Prefs + "LogHeight", _logHeight);
            EditorPrefs.SetFloat(Prefs + "SubscriberSplit", _subSplit.LeftWidth);
            EditorPrefs.SetBool(Prefs + "AutoRefresh", _autoRefresh);
            EditorPrefs.SetBool(Prefs + "HideEmpty", _hideEmpty);
            EditorPrefs.SetString(Prefs + "NewNamespace", _newNamespace ?? "");
            EditorPrefs.SetString(Prefs + "NewFolder", _newFolder ?? "");
        }

        private void OnPlayModeChanged(PlayModeStateChange change)
        {
            if (change == PlayModeStateChange.EnteredPlayMode)
            {
                ClearMonitor();
                _handlerCache.Clear();
            }
            if (change == PlayModeStateChange.EnteredPlayMode || change == PlayModeStateChange.EnteredEditMode)
            {
                _buses.Clear();
                _channels.Clear();
                _selectedBus = null;
                _subsDirty = true;
            }
            GameCoreEditorUI.Repaint();
        }

        private void LoadTypes()
        {
            _types.Clear();
            _typeLookup.Clear();
            foreach (Type type in TypeCache.GetTypesDerivedFrom<IEvent>())
            {
                if (!type.IsValueType || type.IsGenericTypeDefinition || type.IsAbstract) continue;
                if (!s_scripts.TryGetValue(type, out ScriptRef script))
                {
                    script = new ScriptRef();
                    s_scripts[type] = script;
                }
                var info = new EventTypeInfo
                {
                    Type = type,
                    Name = type.Name,
                    Namespace = type.Namespace ?? "",
                    Assembly = type.Assembly.GetName().Name,
                    Fields = DescribeFields(type),
                    Members = GetEditableMembers(type),
                    Script = script
                };
                _types.Add(info);
                _typeLookup[type] = info;
            }
            _types.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            _typeNames = new string[_types.Count];
            for (int i = 0; i < _types.Count; i++)
            {
                bool duplicate = (i > 0 && _types[i - 1].Name == _types[i].Name) || (i + 1 < _types.Count && _types[i + 1].Name == _types[i].Name);
                _typeNames[i] = duplicate ? _types[i].Name + " (" + _types[i].Namespace + ")" : _types[i].Name;
            }
        }

        private void SetStatus(string text, MessageType type = MessageType.None)
        {
            _status = text ?? "";
            _statusType = type;
            GameCoreEditorUI.Repaint();
        }

        private void SetSection(int section)
        {
            _section = section;
            _subsDirty = true;
            SessionState.SetInt(Prefs + "Section", section);
            GameCoreEditorUI.Repaint();
        }

        // ================================================================ recording

        private void OnPublished(Type type)
        {
            if (!_recording || type == null) return;

            if (!_counters.TryGetValue(type, out Counter counter))
            {
                counter = new Counter { Type = type, Name = type.Name, FirstFrame = SafeFrameCount() };
                _counters[type] = counter;
                _counterList.Add(counter);
            }
            counter.Count++;
            counter.Pending++;
            counter.LastTime = EditorApplication.timeSinceStartup;
            _total++;

            if (_logPaused) return;
            _log[_logHead] = new LogEntry { Frame = SafeFrameCount(), Time = (float)(EditorApplication.timeSinceStartup - _playStartTime), Type = type };
            _logHead = (_logHead + 1) % LogCapacity;
            if (_logCount < LogCapacity) _logCount++;
        }

        /// <summary>The hook runs inside the game's Publish call, so it must never throw (Time is main-thread only).</summary>
        private static int SafeFrameCount()
        {
            try { return Time.frameCount; }
            catch (Exception) { return -1; }
        }

        private void ClearMonitor()
        {
            _playStartTime = EditorApplication.timeSinceStartup;
            _counters.Clear();
            _counterList.Clear();
            _logHead = 0;
            _logCount = 0;
            _total = 0;
            _totalRate = 0f;
            _logFilter = null;
            Array.Clear(_log, 0, _log.Length);
        }

        private int CompareCounters(Counter a, Counter b)
        {
            int c;
            switch (_monitorSort)
            {
                case 1: c = a.Count.CompareTo(b.Count); break;
                case 2: c = a.Rate.CompareTo(b.Rate); break;
                case 3: c = a.LastTime.CompareTo(b.LastTime); break;
                case 4: c = a.FirstFrame.CompareTo(b.FirstFrame); break;
                default: c = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase); break;
            }
            if (c == 0) c = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            return _monitorAscending ? c : -c;
        }

        // ================================================================ static logic (unit-testable)

        /// <summary>"int", "float", "bool", "string", "long", "double" for the built-in types, otherwise the type's short name.</summary>
        public static string FriendlyTypeName(Type type)
        {
            if (type == null) return "?";
            if (type == typeof(int)) return "int";
            if (type == typeof(float)) return "float";
            if (type == typeof(bool)) return "bool";
            if (type == typeof(string)) return "string";
            if (type == typeof(long)) return "long";
            if (type == typeof(double)) return "double";
            return type.Name;
        }

        /// <summary>
        /// Members of an event struct that the test publisher can fill: public instance fields (readonly included) and public
        /// instance properties that have a setter or a compiler-generated backing field. Fields first, in declaration order.
        /// </summary>
        public static List<KeyValuePair<string, Type>> GetEditableMembers(Type type)
        {
            var members = new List<KeyValuePair<string, Type>>();
            if (type == null) return members;
            foreach (FieldInfo field in type.GetFields(BindingFlags.Instance | BindingFlags.Public))
                members.Add(new KeyValuePair<string, Type>(field.Name, field.FieldType));
            foreach (PropertyInfo property in type.GetProperties(BindingFlags.Instance | BindingFlags.Public))
            {
                if (property.GetIndexParameters().Length > 0) continue;
                bool backing = type.GetField("<" + property.Name + ">k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic) != null;
                if (property.CanWrite || backing) members.Add(new KeyValuePair<string, Type>(property.Name, property.PropertyType));
            }
            return members;
        }

        /// <summary>One-line field list such as "int Amount, Vector3 Position"; "(no fields)" for an empty event.</summary>
        public static string DescribeFields(Type type)
        {
            List<KeyValuePair<string, Type>> members = GetEditableMembers(type);
            if (members.Count == 0) return "(no fields)";
            var sb = new StringBuilder();
            for (int i = 0; i < members.Count; i++)
            {
                if (i > 0) sb.Append(", ");
                sb.Append(FriendlyTypeName(members[i].Value)).Append(' ').Append(members[i].Key);
            }
            return sb.ToString();
        }

        /// <summary>
        /// Current values of an event's public instance fields and readable public properties (name, boxed value).
        /// A property getter that throws yields the exception message as its value.
        /// </summary>
        public static List<KeyValuePair<string, object>> ReadMembers(object boxedEvent)
        {
            var result = new List<KeyValuePair<string, object>>();
            if (boxedEvent == null) return result;
            Type type = boxedEvent.GetType();
            foreach (FieldInfo field in type.GetFields(BindingFlags.Instance | BindingFlags.Public))
                result.Add(new KeyValuePair<string, object>(field.Name, field.GetValue(boxedEvent)));
            foreach (PropertyInfo property in type.GetProperties(BindingFlags.Instance | BindingFlags.Public))
            {
                if (!property.CanRead || property.GetIndexParameters().Length > 0) continue;
                object value;
                try { value = property.GetValue(boxedEvent); }
                catch (Exception ex) { value = "<" + (ex.InnerException ?? ex).Message + ">"; }
                result.Add(new KeyValuePair<string, object>(property.Name, value));
            }
            return result;
        }

        /// <summary>
        /// Creates a boxed event of <paramref name="type"/> (a struct implementing IEvent) and sets the named members by reflection:
        /// public or private fields (readonly included), auto-property backing fields, then writable properties. Unknown names,
        /// null values for value types and values that cannot be converted to the member type are ignored (the member keeps its default).
        /// </summary>
        public static object CreateEvent(Type type, IReadOnlyDictionary<string, object> fieldValues)
        {
            if (type == null) throw new ArgumentNullException(nameof(type));
            if (!type.IsValueType || !typeof(IEvent).IsAssignableFrom(type))
                throw new ArgumentException(type.Name + " is not a struct that implements IEvent.", nameof(type));

            object boxed = Activator.CreateInstance(type);
            if (fieldValues == null) return boxed;

            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            foreach (KeyValuePair<string, object> pair in fieldValues)
            {
                if (string.IsNullOrEmpty(pair.Key)) continue;
                FieldInfo field = type.GetField(pair.Key, flags) ?? type.GetField("<" + pair.Key + ">k__BackingField", flags);
                if (field != null)
                {
                    if (TryConvert(pair.Value, field.FieldType, out object converted)) field.SetValue(boxed, converted);
                    continue;
                }

                PropertyInfo property = type.GetProperty(pair.Key, BindingFlags.Instance | BindingFlags.Public);
                if (property != null && property.CanWrite && property.GetIndexParameters().Length == 0 &&
                    TryConvert(pair.Value, property.PropertyType, out object propertyValue))
                    property.SetValue(boxed, propertyValue);
            }
            return boxed;
        }

        private static bool TryConvert(object value, Type target, out object converted)
        {
            converted = value;
            if (value == null) return !target.IsValueType;
            // A destroyed UnityEngine.Object reference is passed on as a real null.
            if (value is UnityEngine.Object unityObject && unityObject == null)
            {
                converted = null;
                return !target.IsValueType;
            }
            if (target.IsInstanceOfType(value)) return true;
            try
            {
                converted = target.IsEnum ? Enum.ToObject(target, value) : Convert.ChangeType(value, target, CultureInfo.InvariantCulture);
                return true;
            }
            catch (Exception)
            {
                converted = null;
                return false;
            }
        }

        /// <summary>Publishes a boxed event through <c>IEventBus.Publish&lt;T&gt;(in T, bool)</c> by reflection. Handler exceptions are logged by the bus itself.</summary>
        public static void PublishBoxed(IEventBus bus, object boxedEvent, bool sticky)
        {
            if (bus == null) throw new ArgumentNullException(nameof(bus));
            if (boxedEvent == null) throw new ArgumentNullException(nameof(boxedEvent));
            MethodInfo open = typeof(IEventBus).GetMethod("Publish");
            MethodInfo closed = open.MakeGenericMethod(boxedEvent.GetType());
            // The "in T" parameter is a by-ref parameter: reflection takes the boxed struct in the argument array.
            closed.Invoke(bus, new[] { boxedEvent, (object)sticky });
        }

        /// <summary>Type name without compiler-generated closure classes: "Outer+&lt;&gt;c__DisplayClass4_0" gives "Outer".</summary>
        public static string CleanTypeName(Type type)
        {
            if (type == null) return "?";
            while (type.DeclaringType != null && type.Name.StartsWith("<", StringComparison.Ordinal))
                type = type.DeclaringType;
            return type.Name;
        }

        /// <summary>Readable method name: "&lt;Start&gt;b__3_0" gives "Start (lambda)", "&lt;Start&gt;g__OnHit|3_0" gives "Start.OnHit"; other names are returned as they are.</summary>
        public static string CleanMethodName(string name)
        {
            if (string.IsNullOrEmpty(name) || name[0] != '<') return name ?? "";
            int close = name.IndexOf('>');
            if (close <= 1) return name;
            string outer = name.Substring(1, close - 1);
            string rest = name.Substring(close + 1);
            if (rest.StartsWith("g__", StringComparison.Ordinal))
            {
                int bar = rest.IndexOf('|');
                return outer + "." + (bar > 3 ? rest.Substring(3, bar - 3) : rest.Substring(3));
            }
            return outer + " (lambda)";
        }

        /// <summary>"DeclaringType.Method" of a handler, with closure classes and lambda names cleaned up.</summary>
        public static string DescribeHandler(Delegate handler)
        {
            if (handler == null) return "(null)";
            MethodInfo method = handler.Method;
            return CleanTypeName(method.DeclaringType) + "." + CleanMethodName(method.Name);
        }

        /// <summary>
        /// The object a handler belongs to: its target, or for a lambda the object captured as "this" by the closure.
        /// Null for static handlers and lambdas that capture no instance.
        /// </summary>
        public static object ResolveOwner(Delegate handler)
        {
            object target = handler != null ? handler.Target : null;
            for (int depth = 0; depth < 4 && target != null && !(target is UnityEngine.Object); depth++)
            {
                Type type = target.GetType();
                if (!type.Name.StartsWith("<", StringComparison.Ordinal)) break;
                FieldInfo outer = type.GetField("<>4__this", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (outer == null) return null;
                target = outer.GetValue(target);
            }
            return target;
        }

        /// <summary>"[frame] time  TypeName" as used by the log pane, "Copy log" and "Export…".</summary>
        public static string FormatLogLine(int frame, float time, string typeName)
        {
            return "[" + frame.ToString(CultureInfo.InvariantCulture) + "] " + time.ToString("0.000", CultureInfo.InvariantCulture) + "  " + typeName;
        }

        /// <summary><c>Core.Events.Publish(new T(args));</c> with the parameter names of the widest public constructor as placeholders.</summary>
        public static string BuildPublishSnippet(Type type)
        {
            if (type == null) return "";
            ParameterInfo[] best = new ParameterInfo[0];
            foreach (ConstructorInfo ctor in type.GetConstructors(BindingFlags.Instance | BindingFlags.Public))
            {
                ParameterInfo[] parameters = ctor.GetParameters();
                if (parameters.Length > best.Length) best = parameters;
            }
            var sb = new StringBuilder("Core.Events.Publish(new ").Append(type.Name).Append('(');
            for (int i = 0; i < best.Length; i++)
            {
                if (i > 0) sb.Append(", ");
                sb.Append(best[i].Name);
            }
            return sb.Append("));").ToString();
        }

        /// <summary>A subscribe call plus an empty handler method for <paramref name="type"/>.</summary>
        public static string BuildSubscribeSnippet(Type type)
        {
            if (type == null) return "";
            string name = type.Name;
            string handler = "On" + (name.EndsWith("Event", StringComparison.Ordinal) && name.Length > 5 ? name.Substring(0, name.Length - 5) : name);
            return "// private readonly SubscriptionBag _subscriptions = new SubscriptionBag();  (call _subscriptions.Dispose() to unsubscribe)\n" +
                   "_subscriptions.Add(Core.Events.Subscribe<" + name + ">(" + handler + "));\n\n" +
                   "private void " + handler + "(" + name + " evt)\n{\n}\n";
        }

        /// <summary>True when <paramref name="source"/> contains "struct TypeName"; <paramref name="line"/> is the 1-based line of the declaration.</summary>
        public static bool SourceDeclaresStruct(string source, string typeName, out int line)
        {
            line = 0;
            if (string.IsNullOrEmpty(source) || string.IsNullOrEmpty(typeName)) return false;
            Match match = Regex.Match(source, @"\bstruct\s+" + Regex.Escape(typeName) + @"\b");
            if (!match.Success) return false;
            line = 1;
            for (int i = 0; i < match.Index; i++)
                if (source[i] == '\n') line++;
            return true;
        }

        /// <summary>Valid event type name: letters, digits and underscores only, upper-case first letter, always ending in "Event". "" when nothing usable is left.</summary>
        public static string SanitizeEventName(string raw)
        {
            string name = SanitizeIdentifier(raw);
            if (name.Length == 0) return "";
            if (!name.EndsWith("Event", StringComparison.Ordinal)) name += "Event";
            return name;
        }

        /// <summary>Valid member name: letters, digits and underscores only, upper-case first letter ("_" is put in front of a leading digit). "" when nothing usable is left.</summary>
        public static string SanitizeIdentifier(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            var sb = new StringBuilder(raw.Length);
            for (int i = 0; i < raw.Length; i++)
                if (char.IsLetterOrDigit(raw[i]) || raw[i] == '_') sb.Append(raw[i]);
            if (sb.Length == 0) return "";
            if (char.IsDigit(sb[0])) sb.Insert(0, '_');
            sb[0] = char.ToUpperInvariant(sb[0]);
            return sb.ToString();
        }

        /// <summary>Problem with the "New event" form, or null when the script can be generated. Fields with an empty name are ignored. Does not look at the disk.</summary>
        public static string ValidateNewEvent(string name, string folder, IReadOnlyList<(string type, string name)> fields)
        {
            string typeName = SanitizeEventName(name);
            if (typeName.Length == 0) return "Type a name for the event, for example \"EnemyKilled\".";
            folder = (folder ?? "").Replace('\\', '/').TrimEnd('/');
            if (folder != "Assets" && !folder.StartsWith("Assets/", StringComparison.Ordinal)) return "The folder must be inside Assets.";
            if (folder.Contains("..")) return "The folder must not contain \"..\".";

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (fields != null)
            {
                for (int i = 0; i < fields.Count; i++)
                {
                    if (string.IsNullOrWhiteSpace(fields[i].name)) continue;
                    string fieldName = SanitizeIdentifier(fields[i].name);
                    if (fieldName.Length == 0) return "Field " + (i + 1) + " has no valid name (use letters, digits and underscores).";
                    if (string.IsNullOrWhiteSpace(fields[i].type)) return "Field '" + fieldName + "' has no type.";
                    if (fieldName == typeName) return "A field cannot have the same name as the event (" + typeName + ").";
                    if (!seen.Add(fieldName)) return "Two fields are both called '" + fieldName + "'.";
                }
            }
            return null;
        }

        /// <summary>
        /// Source of a <c>public readonly struct Name : IEvent</c> with one public readonly field per entry and a constructor that sets them all.
        /// The name is sanitised and gets the "Event" suffix when missing; fields with an empty name are skipped; an empty namespace
        /// gives a file without a namespace block; "using UnityEngine;" is added only when a field type needs it.
        /// </summary>
        public static string BuildEventSource(string name, string ns, IReadOnlyList<(string type, string name)> fields)
        {
            string typeName = SanitizeEventName(name);
            if (typeName.Length == 0) typeName = "NewEvent";
            var valid = new List<(string type, string name, string parameter)>();
            bool needsUnity = false;
            if (fields != null)
            {
                for (int i = 0; i < fields.Count; i++)
                {
                    string fieldName = SanitizeIdentifier(fields[i].name);
                    string fieldType = (fields[i].type ?? "").Trim();
                    if (fieldName.Length == 0 || fieldType.Length == 0) continue;
                    string parameter = char.ToLowerInvariant(fieldName[0]) + fieldName.Substring(1);
                    if (Keywords.Contains(parameter)) parameter = "@" + parameter;
                    valid.Add((fieldType, fieldName, parameter));
                    needsUnity |= UnityTypeNames.Contains(fieldType);
                }
            }

            ns = (ns ?? "").Trim();
            bool hasNamespace = ns.Length > 0;
            string indent = hasNamespace ? "    " : "";
            var args = new StringBuilder();
            var parameters = new StringBuilder();
            for (int i = 0; i < valid.Count; i++)
            {
                if (i > 0)
                {
                    args.Append(", ");
                    parameters.Append(", ");
                }
                args.Append(valid[i].parameter);
                parameters.Append(valid[i].type).Append(' ').Append(valid[i].parameter);
            }

            var sb = new StringBuilder(512);
            sb.Append("// Usage:\n");
            sb.Append("//   Core.Events.Publish(new ").Append(typeName).Append('(').Append(args).Append("));\n");
            sb.Append("//   IDisposable subscription = Core.Events.Subscribe<").Append(typeName).Append(">(evt => { /* react */ });\n");
            sb.Append("//   subscription.Dispose(); // when the listener goes away (or collect subscriptions in a SubscriptionBag)\n");
            sb.Append("using GameCore.Kernel;\n");
            if (needsUnity) sb.Append("using UnityEngine;\n");
            sb.Append('\n');
            if (hasNamespace) sb.Append("namespace ").Append(ns).Append("\n{\n");
            sb.Append(indent).Append("public readonly struct ").Append(typeName).Append(" : IEvent\n");
            sb.Append(indent).Append("{\n");
            for (int i = 0; i < valid.Count; i++)
                sb.Append(indent).Append("    public readonly ").Append(valid[i].type).Append(' ').Append(valid[i].name).Append(";\n");
            if (valid.Count > 0)
            {
                sb.Append('\n');
                sb.Append(indent).Append("    public ").Append(typeName).Append('(').Append(parameters).Append(")\n");
                sb.Append(indent).Append("    {\n");
                for (int i = 0; i < valid.Count; i++)
                {
                    bool same = valid[i].parameter == valid[i].name;
                    sb.Append(indent).Append("        ").Append(same ? "this." : "").Append(valid[i].name).Append(" = ").Append(valid[i].parameter).Append(";\n");
                }
                sb.Append(indent).Append("    }\n");
            }
            sb.Append(indent).Append("}\n");
            if (hasNamespace) sb.Append("}\n");
            return sb.ToString();
        }

        // ================================================================ GUI root

        public void OnGUI()
        {
            if (Event.current.type == EventType.Layout)
                PrepareFrame();

            DrawSectionToolbar();
            if (_section == 0)
            {
                DrawMonitorToolbar();
                DrawMonitor();
            }
            else if (_section == 1)
            {
                DrawSubscriberToolbar();
                DrawSubscribers();
                DrawPublisher();
            }
            else
            {
                DrawCatalogToolbar();
                DrawCatalog();
                DrawPublisher();
            }

            GameCoreEditorUI.StatusBar(_status,
                _types.Count + " types, " + _total + " published, " + _totalRate.ToString("0") + "/s", _statusType);
        }

        /// <summary>Everything that decides which controls exist is latched here, during Layout only.</summary>
        private void PrepareFrame()
        {
            if (_hasPendingPubType)
            {
                _pubType = _pendingPubType;
                _hasPendingPubType = false;
            }
            if (_pubType == null && _types.Count > 0) _pubType = _types[0].Type;
            _scriptBudget = 3;

            if (_section == 0)
            {
                _monitorHasData = _counterList.Count > 0;
                _monitorView.Clear();
                for (int i = 0; i < _counterList.Count; i++)
                    if (GameCoreEditorUI.Matches(_counterList[i].Name, _search)) _monitorView.Add(_counterList[i]);
                _monitorView.Sort(_monitorComparison);

                _logView.Clear();
                for (int i = 0; i < _logCount; i++)
                {
                    LogEntry entry = _log[(_logHead - 1 - i + LogCapacity * 2) % LogCapacity];
                    if (entry.Type == null || (_logFilter != null && entry.Type != _logFilter)) continue;
                    if (!GameCoreEditorUI.Matches(entry.Type.Name, _search)) continue;
                    _logView.Add(entry);
                }
            }
            else if (_section == 1)
            {
                PrepareSubscribers();
            }
            else
            {
                _catalogView.Clear();
                for (int i = 0; i < _types.Count; i++)
                {
                    EventTypeInfo info = _types[i];
                    if (GameCoreEditorUI.Matches(info.Name, _search) || GameCoreEditorUI.Matches(info.Namespace, _search) || GameCoreEditorUI.Matches(info.Fields, _search))
                        _catalogView.Add(info);
                }
                _catalogView.Sort((a, b) =>
                {
                    int c = _catalogSort == 1 ? string.Compare(a.Namespace, b.Namespace, StringComparison.OrdinalIgnoreCase)
                        : _catalogSort == 2 ? string.Compare(a.Assembly, b.Assembly, StringComparison.OrdinalIgnoreCase) : 0;
                    if (c == 0) c = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
                    return _catalogAscending ? c : -c;
                });
            }
        }

        private void DrawSectionToolbar()
        {
            GameCoreEditorUI.BeginToolbar();
            int wanted = _section;
            if (GameCoreEditorUI.ToolbarToggle(_section == 0, "Monitor", 66f, "Counts and logs every publish while playing") && _section != 0) wanted = 0;
            if (GameCoreEditorUI.ToolbarToggle(_section == 1, "Subscribers", 84f, "Who listens to which event, and the last sticky values") && _section != 1) wanted = 1;
            if (GameCoreEditorUI.ToolbarToggle(_section == 2, "Catalog", 62f, "Every IEvent struct in the project") && _section != 2) wanted = 2;
            GUILayout.Space(6f);
            _search = GameCoreEditorUI.SearchField(_search, 100f);
            GameCoreEditorUI.EndToolbar();

            if (wanted != _section)
            {
                SetSection(wanted);
                GUIUtility.ExitGUI();
            }
        }

        private static void PaintRow(Rect rect, int index, bool selected)
        {
            if (Event.current.type != EventType.Repaint) return;
            if (selected) EditorGUI.DrawRect(rect, GameCoreEditorUI.RowSelected);
            else if (rect.Contains(Event.current.mousePosition)) EditorGUI.DrawRect(rect, GameCoreEditorUI.RowHover);
            else if ((index & 1) == 1) EditorGUI.DrawRect(rect, GameCoreEditorUI.RowZebra);
        }

        private static bool MiniButton(Rect rect, string text, string tooltip = null)
        {
            return GUI.Button(new Rect(rect.x + 1f, rect.y + 2f, rect.width - 2f, rect.height - 4f), new GUIContent(text, tooltip), EditorStyles.miniButton);
        }

        // ================================================================ monitor

        private void DrawMonitorToolbar()
        {
            GameCoreEditorUI.BeginToolbar();
            _recording = GameCoreEditorUI.ToolbarToggle(_recording, "Recording", 0f, "Off: publishes are neither counted nor logged");
            using (new EditorGUI.DisabledScope(_total == 0))
            {
                if (GameCoreEditorUI.ToolbarButton("Clear", 0f, "Reset the counters and the log"))
                {
                    if (EditorUtility.DisplayDialog("Clear event monitor",
                            "Reset the counters of " + _counterList.Count + " event types and the log of the last " + _logCount + " publishes? This cannot be undone.",
                            "Clear", "Cancel"))
                    {
                        ClearMonitor();
                        SetStatus("Monitor cleared.");
                    }
                    GUIUtility.ExitGUI();
                }
            }
            GUILayout.Space(8f);
            _logPaused = GameCoreEditorUI.ToolbarToggle(_logPaused, "Pause log", 0f, "Keep counting but stop appending to the log");
            GUILayout.FlexibleSpace();
            using (new EditorGUI.DisabledScope(_logView.Count == 0))
            {
                if (GameCoreEditorUI.ToolbarButton("Copy log", 0f, "Copy the visible log lines to the clipboard"))
                {
                    EditorGUIUtility.systemCopyBuffer = BuildLogText();
                    SetStatus("Copied " + _logView.Count + " log lines.");
                }
                if (GameCoreEditorUI.ToolbarButton("Export…", 0f, "Save the visible log lines to a text file"))
                {
                    string path = EditorUtility.SaveFilePanel("Export event log", "", "event-log.txt", "txt");
                    if (!string.IsNullOrEmpty(path))
                    {
                        try
                        {
                            File.WriteAllText(path, BuildLogText());
                            SetStatus("Exported " + _logView.Count + " log lines to " + path);
                        }
                        catch (Exception ex)
                        {
                            SetStatus("Export failed: " + ex.Message, MessageType.Error);
                        }
                    }
                    GUIUtility.ExitGUI();
                }
            }
            GameCoreEditorUI.EndToolbar();
        }

        private string BuildLogText()
        {
            var sb = new StringBuilder(_logView.Count * 32);
            for (int i = _logView.Count - 1; i >= 0; i--) // oldest first
                sb.Append(FormatLogLine(_logView[i].Frame, _logView[i].Time, _logView[i].Type.FullName)).Append('\n');
            return sb.ToString();
        }

        private void DrawMonitor()
        {
            if (!_monitorHasData)
            {
                GameCoreEditorUI.EmptyStateFill(Application.isPlaying
                    ? (_recording
                        ? "No event has been published yet.\nEvery Core.Events.Publish shows up here as soon as it happens."
                        : "Recording is off.\nTurn \"Recording\" on in the toolbar to count and log publishes.")
                    : "Enter Play Mode to record events.\n" + _types.Count + " event types are declared in this project; see \"Catalog\".");
                return;
            }

            bool wide = GameCoreEditorUI.PaneWidth >= 700f;
            Rect header = GameCoreEditorUI.HeaderRow();
            if (wide) MonitorHeader(GameCoreEditorUI.TakeRight(ref header, 84f), "First frame", 4);
            MonitorHeader(GameCoreEditorUI.TakeRight(ref header, 84f), "Last", 3);
            MonitorHeader(GameCoreEditorUI.TakeRight(ref header, 72f), "Per second", 2);
            MonitorHeader(GameCoreEditorUI.TakeRight(ref header, 70f), "Count", 1);
            MonitorHeader(header, "Event type (click to filter the log)", 0);

            double now = EditorApplication.timeSinceStartup;
            _monitorScroll = EditorGUILayout.BeginScrollView(_monitorScroll, GUILayout.ExpandHeight(true));
            if (_monitorView.Count == 0)
                GUILayout.Label("No recorded event type matches the search.", GameCoreEditorUI.EmptyState);
            for (int i = 0; i < _monitorView.Count; i++)
            {
                Counter c = _monitorView[i];
                Rect full = GameCoreEditorUI.Row(i, c.Type == _logFilter, out bool clicked);
                Rect r = full;
                if (wide) GUI.Label(GameCoreEditorUI.TakeRight(ref r, 84f), c.FirstFrame.ToString(), GameCoreEditorUI.RowLabelMuted);
                double age = now - c.LastTime;
                GUI.Label(GameCoreEditorUI.TakeRight(ref r, 84f), age < 1.0 ? "now" : (int)age + " s ago", GameCoreEditorUI.RowLabelMuted);
                Rect rateRect = GameCoreEditorUI.TakeRight(ref r, 72f);
                float rate = age > 2.0 ? 0f : c.Rate;
                string rateText = rate.ToString(rate < 10f ? "0.0" : "0") + "/s";
                if (rate > 120f) GameCoreEditorUI.Pill(new Rect(rateRect.x + 4f, rateRect.y, rateRect.width - 4f, rateRect.height), rateText, GameCoreEditorUI.Bad);
                else if (rate > 30f) GameCoreEditorUI.Pill(new Rect(rateRect.x + 4f, rateRect.y, rateRect.width - 4f, rateRect.height), rateText, GameCoreEditorUI.Warn);
                else GUI.Label(rateRect, rateText, GameCoreEditorUI.RowLabelMuted);
                GUI.Label(GameCoreEditorUI.TakeRight(ref r, 70f), c.Count.ToString(), BoldRow);
                GUI.Label(r, new GUIContent(c.Name, c.Type.FullName), GameCoreEditorUI.RowLabel);

                if (clicked)
                {
                    _logFilter = _logFilter == c.Type ? null : c.Type;
                    _logScroll = Vector2.zero;
                    GameCoreEditorUI.Repaint();
                }
                if (GameCoreEditorUI.RowContextClick(full)) ShowTypeMenu(c.Type);
            }
            EditorGUILayout.EndScrollView();

            DrawLogDivider();
            DrawLog();
        }

        private void MonitorHeader(Rect rect, string text, int column)
        {
            if (!GameCoreEditorUI.SortHeader(rect, text, _monitorSort == column, _monitorAscending)) return;
            if (_monitorSort == column) _monitorAscending = !_monitorAscending;
            else
            {
                _monitorSort = column;
                _monitorAscending = column == 0;
            }
        }

        private void DrawLogDivider()
        {
            Rect rect = GUILayoutUtility.GetRect(10f, 5f, GUILayout.ExpandWidth(true));
            EditorGUIUtility.AddCursorRect(rect, MouseCursor.ResizeVertical);
            Event e = Event.current;
            if (e.type == EventType.Repaint) EditorGUI.DrawRect(new Rect(rect.x, rect.y + 2f, rect.width, 1f), GameCoreEditorUI.Line);
            if (e.type == EventType.MouseDown && e.button == 0 && rect.Contains(e.mousePosition))
            {
                _draggingLog = true;
                e.Use();
            }
            else if (_draggingLog && e.type == EventType.MouseDrag)
            {
                _logHeight = Mathf.Clamp(_logHeight - e.delta.y, 60f, 600f);
                e.Use();
                GameCoreEditorUI.Repaint();
            }
            else if (_draggingLog && e.rawType == EventType.MouseUp)
            {
                _draggingLog = false;
                EditorPrefs.SetFloat(Prefs + "LogHeight", _logHeight);
            }
        }

        private void DrawLog()
        {
            Rect header = GameCoreEditorUI.HeaderRow();
            if (_logFilter != null)
            {
                Rect clear = GameCoreEditorUI.TakeRight(ref header, 96f);
                if (GUI.Button(clear, new GUIContent("Show all types", "Remove the type filter"), EditorStyles.miniButton)) _logFilter = null;
            }
            GUI.Label(GameCoreEditorUI.TakeLeft(ref header, 64f), "Frame", GameCoreEditorUI.HeaderLabel);
            GUI.Label(GameCoreEditorUI.TakeLeft(ref header, 72f), new GUIContent("Time", "Seconds since Play started (or since the last Clear)"), GameCoreEditorUI.HeaderLabel);
            GUI.Label(header, "Log, newest first: " + _logView.Count + " of the last " + _logCount + " publishes" +
                              (_logFilter != null ? " (only " + _logFilter.Name + ")" : "") + (_logPaused ? " · paused" : ""), GameCoreEditorUI.HeaderLabel);

            _logScroll = EditorGUILayout.BeginScrollView(_logScroll, GUILayout.Height(_logHeight));
            int total = _logView.Count;
            if (Event.current.type == EventType.Layout)
            {
                _logFirst = Mathf.Clamp((int)(_logScroll.y / LogRowHeight) - 1, 0, Mathf.Max(0, total - 1));
                _logLast = Mathf.Min(total, _logFirst + (int)(_logViewHeight / LogRowHeight) + 4);
            }
            int first = Mathf.Min(_logFirst, total);
            int last = Mathf.Min(_logLast, total);
            GUILayout.Space(first * LogRowHeight);
            for (int i = first; i < last; i++)
            {
                LogEntry entry = _logView[i];
                Rect r = GUILayoutUtility.GetRect(10f, LogRowHeight, GUILayout.ExpandWidth(true));
                if (Event.current.type != EventType.Repaint) continue;
                if ((i & 1) == 1) EditorGUI.DrawRect(r, GameCoreEditorUI.RowZebra);
                GUI.Label(GameCoreEditorUI.TakeLeft(ref r, 64f), entry.Frame.ToString(), GameCoreEditorUI.RowLabelMuted);
                GUI.Label(GameCoreEditorUI.TakeLeft(ref r, 72f), entry.Time.ToString("0.00"), GameCoreEditorUI.RowLabelMuted);
                GUI.Label(r, entry.Type.Name, GameCoreEditorUI.RowLabel);
            }
            GUILayout.Space((total - last) * LogRowHeight);
            EditorGUILayout.EndScrollView();
            if (Event.current.type == EventType.Repaint) _logViewHeight = GUILayoutUtility.GetLastRect().height;
        }

        private void ShowTypeMenu(Type type)
        {
            var menu = new GenericMenu();
            menu.AddItem(new GUIContent("Copy type name"), false, () => EditorGUIUtility.systemCopyBuffer = type.FullName);
            menu.AddItem(new GUIContent("Copy Core.Events.Publish snippet"), false, () => CopySnippet(BuildPublishSnippet(type)));
            menu.AddItem(new GUIContent("Copy subscribe snippet"), false, () => CopySnippet(BuildSubscribeSnippet(type)));
            menu.AddSeparator("");
            if (_typeLookup.TryGetValue(type, out EventTypeInfo info) && info.Script.State != 3)
                menu.AddItem(new GUIContent("Open script"), false, () => OpenScript(info));
            else
                menu.AddDisabledItem(new GUIContent("Open script"));
            menu.AddItem(new GUIContent("Show subscribers"), false, () =>
            {
                _selectedType = type;
                _selectedBus = null;
                _collapsed.Remove(type);
                SetSection(1);
            });
            menu.AddItem(new GUIContent("Show only this type in the monitor log"), false, () =>
            {
                _logFilter = type;
                SetSection(0);
            });
            menu.AddItem(new GUIContent("Use in the test publisher"), false, () => SetPublisherType(type));
            menu.ShowAsContext();
        }

        private void CopySnippet(string text)
        {
            EditorGUIUtility.systemCopyBuffer = text;
            int newline = text.IndexOf('\n');
            SetStatus("Copied: " + (newline > 0 ? text.Substring(0, newline) + " …" : text));
        }

        // ================================================================ subscribers

        private void CollectBuses(ServiceContainer scope, int depth)
        {
            if (scope == null || depth > 8) return;
            try
            {
                if (scope.TryResolve<IEventBus>(out IEventBus bus) && bus != null)
                {
                    if (bus is EventBus concrete)
                    {
                        if (!_buses.Contains(concrete)) _buses.Add(concrete);
                    }
                    else
                    {
                        _otherBusType = bus.GetType().Name;
                    }
                }

                IReadOnlyList<ServiceContainer> children = scope.Children;
                for (int i = 0; i < children.Count; i++)
                    CollectBuses(children[i], depth + 1);
            }
            catch (Exception)
            {
                // A scope that is being disposed throws; skip it.
            }
        }

        private void RefreshSubscribers()
        {
            _buses.Clear();
            _channels.Clear();
            _otherBusType = null;
            _subsDirty = false;
            ServiceContainer root = Application.isPlaying ? GameCoreContext.RootContainer : null;
            if (root == null) return;

            CollectBuses(root, 0);
            for (int b = 0; b < _buses.Count; b++)
            {
                try { _buses[b].GetDebugSnapshot(_scratch); }
                catch (Exception) { continue; }
                for (int i = 0; i < _scratch.Count; i++)
                    _channels.Add(new ChannelRow { Bus = _buses[b], BusIndex = b, Info = _scratch[i] });
            }
            _scratch.Clear();
            _channels.Sort((x, y) =>
            {
                int c = string.Compare(x.Info.EventType.Name, y.Info.EventType.Name, StringComparison.OrdinalIgnoreCase);
                return c != 0 ? c : x.BusIndex.CompareTo(y.BusIndex);
            });
            if (_handlerCache.Count > 2048) _handlerCache.Clear();
        }

        private void PrepareSubscribers()
        {
            if (!Application.isPlaying)
            {
                _subsProblem = "Enter Play Mode to see who subscribes to which event.\nThe test publisher below can already be filled in.";
            }
            else if (GameCoreContext.RootContainer == null)
            {
                _subsProblem = "GameCore has not booted yet.\nAdd a GameCoreRoot to the scene (GameCore > Quick Setup Scene) and enter Play Mode again.";
            }
            else
            {
                if (_subsDirty) RefreshSubscribers();
                if (_buses.Count == 0)
                    _subsProblem = _otherBusType != null
                        ? "IEventBus is implemented by " + _otherBusType + ".\nThe subscriber view needs GameCore's EventBus debug snapshot."
                        : "No IEventBus is registered in the root container.";
                else
                    _subsProblem = null;
            }

            _shown.Clear();
            _tree.Clear();
            _detailValid = false;
            _detailMembers.Clear();
            if (_subsProblem != null) return;

            for (int i = 0; i < _channels.Count; i++)
            {
                ChannelRow channel = _channels[i];
                EventChannelDebugInfo info = channel.Info;
                if (_hideEmpty && info.Handlers.Length == 0 && !info.HasLast) continue;

                bool typeMatches = GameCoreEditorUI.Matches(info.EventType.Name, _search);
                bool anyHandler = false;
                if (!typeMatches)
                {
                    for (int h = 0; h < info.Handlers.Length && !anyHandler; h++)
                    {
                        HandlerInfo handler = GetHandlerInfo(info.Handlers[h]);
                        anyHandler = GameCoreEditorUI.Matches(handler.Label, _search) || GameCoreEditorUI.Matches(handler.OwnerName, _search);
                    }
                    if (!anyHandler) continue;
                }

                int shownIndex = _shown.Count;
                _shown.Add(channel);
                _tree.Add(new TreeRow { Channel = shownIndex, Handler = -1 });
                if (!_collapsed.Contains(info.EventType))
                {
                    for (int h = 0; h < info.Handlers.Length; h++)
                    {
                        if (!typeMatches)
                        {
                            HandlerInfo handler = GetHandlerInfo(info.Handlers[h]);
                            if (!GameCoreEditorUI.Matches(handler.Label, _search) && !GameCoreEditorUI.Matches(handler.OwnerName, _search)) continue;
                        }
                        _tree.Add(new TreeRow { Channel = shownIndex, Handler = h });
                    }
                }

                if (!_detailValid && info.EventType == _selectedType && (_selectedBus == null || ReferenceEquals(_selectedBus, channel.Bus)))
                {
                    _detailValid = true;
                    _detail = channel;
                    if (info.HasLast && info.LastEvent != null)
                    {
                        try { _detailMembers.AddRange(ReadMembers(info.LastEvent)); }
                        catch (Exception) { _detailMembers.Clear(); }
                    }
                }
            }
        }

        private HandlerInfo GetHandlerInfo(Delegate handler)
        {
            if (handler == null) return new HandlerInfo { Label = "(null)", OwnerName = "" };
            if (_handlerCache.TryGetValue(handler, out HandlerInfo info)) return info;

            info = new HandlerInfo { Label = "?", OwnerName = "" };
            try
            {
                info.Label = DescribeHandler(handler);
                object owner = ResolveOwner(handler);
                if (owner is UnityEngine.Object unityOwner)
                {
                    info.HasUnityOwner = true;
                    info.Owner = unityOwner;
                    info.OwnerName = unityOwner != null ? unityOwner.name + " (" + unityOwner.GetType().Name + ")" : "";
                }
                else if (owner != null) info.OwnerName = CleanTypeName(owner.GetType()) + " instance";
                else info.OwnerName = handler.Target == null ? "static" : CleanTypeName(handler.Method.DeclaringType) + " lambda";
            }
            catch (Exception)
            {
                // Reflection on an exotic delegate failed; the label stays "?".
            }
            _handlerCache[handler] = info;
            return info;
        }

        private void DrawSubscriberToolbar()
        {
            GameCoreEditorUI.BeginToolbar();
            EditorGUI.BeginChangeCheck();
            _autoRefresh = GameCoreEditorUI.ToolbarToggle(_autoRefresh, "Auto refresh", 0f, "Re-read the subscriber lists about ten times per second");
            _hideEmpty = GameCoreEditorUI.ToolbarToggle(_hideEmpty, "Hide empty", 0f, "Hide event types without handlers and without a sticky value");
            if (EditorGUI.EndChangeCheck()) SavePrefs();
            using (new EditorGUI.DisabledScope(!Application.isPlaying))
            {
                if (GameCoreEditorUI.ToolbarButton("Refresh", 0f, "Re-read the subscriber lists now")) _subsDirty = true;
            }
            if (GameCoreEditorUI.ToolbarButton("Expand all")) _collapsed.Clear();
            if (GameCoreEditorUI.ToolbarButton("Collapse all"))
                for (int i = 0; i < _channels.Count; i++) _collapsed.Add(_channels[i].Info.EventType);
            GUILayout.FlexibleSpace();

            bool anySticky = false;
            for (int i = 0; i < _channels.Count; i++) anySticky |= _channels[i].Info.HasLast;
            using (new EditorGUI.DisabledScope(!anySticky))
            {
                if (GameCoreEditorUI.ToolbarButton("Clear all sticky…", 0f, anySticky ? "Forget the last sticky value of every event type" : "No event type has a sticky value"))
                {
                    ClearAllSticky();
                    GUIUtility.ExitGUI();
                }
            }
            GameCoreEditorUI.EndToolbar();
        }

        private void DrawSubscribers()
        {
            if (_subsProblem != null)
            {
                GameCoreEditorUI.EmptyStateFill(_subsProblem);
                return;
            }

            GameCoreEditorUI.BeginSplit(_subSplit, GameCoreEditorUI.PaneWidth);
            Rect header = GameCoreEditorUI.HeaderRow();
            GUI.Label(header, _shown.Count + " event types" + (_buses.Count > 1 ? " in " + _buses.Count + " scopes" : "") + " · handlers", GameCoreEditorUI.HeaderLabel);
            _treeScroll = EditorGUILayout.BeginScrollView(_treeScroll, GUILayout.ExpandHeight(true));
            if (_tree.Count == 0)
                GUILayout.Label(_channels.Count == 0
                    ? "Nobody has subscribed to an event yet.\nAn event type appears here after the first Subscribe or sticky Publish."
                    : "No event type or handler matches the search and filters.", GameCoreEditorUI.EmptyState);
            for (int i = 0; i < _tree.Count; i++)
            {
                ChannelRow channel = _shown[_tree[i].Channel];
                if (_tree[i].Handler < 0) DrawTypeRow(i, channel);
                else DrawHandlerRow(i, channel, _tree[i].Handler);
            }
            EditorGUILayout.EndScrollView();

            GameCoreEditorUI.SplitDivider(_subSplit);
            DrawDetail();
            GameCoreEditorUI.EndSplit();
        }

        private void DrawTypeRow(int index, ChannelRow channel)
        {
            EventChannelDebugInfo info = channel.Info;
            bool selected = info.EventType == _selectedType && (_selectedBus == null || ReferenceEquals(_selectedBus, channel.Bus));
            Rect full = GameCoreEditorUI.Row(index, selected, out bool clicked);
            Rect r = full;
            Rect arrow = GameCoreEditorUI.TakeLeft(ref r, 18f);
            GUI.Label(arrow, _collapsed.Contains(info.EventType) ? "▶" : "▼", GameCoreEditorUI.RowLabelMuted);
            if (info.HasLast)
                GameCoreEditorUI.Pill(GameCoreEditorUI.TakeRight(ref r, GameCoreEditorUI.PillWidth("STICKY")), "STICKY", GameCoreEditorUI.Accent);
            GUI.Label(GameCoreEditorUI.TakeRight(ref r, 104f), info.SyncCount + " sync · " + info.AsyncCount + " async", GameCoreEditorUI.RowLabelRight);
            if (_buses.Count > 1) GUI.Label(GameCoreEditorUI.TakeRight(ref r, 56f), "scope " + (channel.BusIndex + 1), GameCoreEditorUI.RowLabelMuted);
            GUI.Label(r, new GUIContent(info.EventType.Name, info.EventType.FullName), BoldRow);

            if (clicked)
            {
                if (Event.current.mousePosition.x < arrow.xMax)
                {
                    if (!_collapsed.Remove(info.EventType)) _collapsed.Add(info.EventType);
                }
                else
                {
                    _selectedType = info.EventType;
                    _selectedBus = channel.Bus;
                }
                GameCoreEditorUI.Repaint();
            }
            if (GameCoreEditorUI.RowContextClick(full)) ShowTypeMenu(info.EventType);
        }

        private void DrawHandlerRow(int index, ChannelRow channel, int handlerIndex)
        {
            Rect full = GUILayoutUtility.GetRect(10f, GameCoreEditorUI.RowHeight, GUILayout.ExpandWidth(true));
            Delegate[] handlers = channel.Info.Handlers;
            if (handlerIndex >= handlers.Length) return;
            HandlerInfo handler = GetHandlerInfo(handlers[handlerIndex]);
            bool destroyed = handler.HasUnityOwner && handler.Owner == null;

            PaintRow(full, index, false);
            Rect r = full;
            GameCoreEditorUI.TakeLeft(ref r, 22f);
            if (destroyed)
                GameCoreEditorUI.Pill(GameCoreEditorUI.TakeRight(ref r, GameCoreEditorUI.PillWidth("DESTROYED")), "DESTROYED", GameCoreEditorUI.Bad);
            else if (handler.HasUnityOwner && MiniButton(GameCoreEditorUI.TakeRight(ref r, 44f), "Ping", "Ping " + handler.OwnerName))
            {
                EditorGUIUtility.PingObject(handler.Owner);
                Selection.activeObject = handler.Owner;
            }
            GUI.Label(GameCoreEditorUI.TakeLeft(ref r, 42f), handlerIndex < channel.Info.SyncCount ? "sync" : "async", GameCoreEditorUI.RowLabelMuted);
            Rect ownerRect = GameCoreEditorUI.TakeRight(ref r, Mathf.Min(190f, r.width * 0.45f));
            GUI.Label(r, new GUIContent(handler.Label, handler.Label), GameCoreEditorUI.RowLabel);
            GUI.Label(ownerRect, new GUIContent(destroyed ? "owner was destroyed without unsubscribing" : handler.OwnerName,
                destroyed ? "This handler still receives events although its object is gone. Dispose the subscription in OnDestroy." : handler.OwnerName),
                GameCoreEditorUI.RowLabelMuted);

            if (GameCoreEditorUI.RowContextClick(full))
            {
                var menu = new GenericMenu();
                menu.AddItem(new GUIContent("Copy handler name"), false, () => EditorGUIUtility.systemCopyBuffer = handler.Label);
                if (handler.HasUnityOwner && !destroyed) menu.AddItem(new GUIContent("Ping owner"), false, () => EditorGUIUtility.PingObject(handler.Owner));
                else menu.AddDisabledItem(new GUIContent("Ping owner"));
                menu.ShowAsContext();
            }
        }

        private void DrawDetail()
        {
            if (!_detailValid)
            {
                GameCoreEditorUI.EmptyStateFill("Select an event type to see its last sticky value.");
                return;
            }

            EventChannelDebugInfo info = _detail.Info;
            _detailScroll = EditorGUILayout.BeginScrollView(_detailScroll, GUILayout.ExpandHeight(true));
            GUILayout.Space(4f);
            GUILayout.Label(info.EventType.Name, GameCoreEditorUI.Title);
            GameCoreEditorUI.Field("Type", info.EventType.FullName);
            GameCoreEditorUI.Field("Handlers", info.SyncCount + " sync, " + info.AsyncCount + " async");
            GameCoreEditorUI.Field("Sticky", info.HasLast ? "has a last value, replayed to Subscribe(replayLast: true)" : "no last value");
            if (info.HasLast)
            {
                GUILayout.Space(4f);
                GUILayout.Label("Last sticky event", EditorStyles.miniBoldLabel);
                if (_detailMembers.Count == 0) GUILayout.Label("(no public fields)", GameCoreEditorUI.WrapMini);
                for (int i = 0; i < _detailMembers.Count; i++)
                {
                    object value = _detailMembers[i].Value;
                    var unityValue = value as UnityEngine.Object;
                    string text;
                    if (value == null) text = "null";
                    else if (value is UnityEngine.Object) text = unityValue != null ? unityValue.name + " (" + unityValue.GetType().Name + ")" : "null (destroyed)";
                    else text = Convert.ToString(value, CultureInfo.InvariantCulture);
                    EditorGUILayout.BeginHorizontal();
                    GameCoreEditorUI.Field(_detailMembers[i].Key, text, 110f);
                    if (unityValue != null && GUILayout.Button("Ping", EditorStyles.miniButton, GUILayout.Width(42f)))
                        EditorGUIUtility.PingObject(unityValue);
                    EditorGUILayout.EndHorizontal();
                }
            }

            GUILayout.Space(6f);
            EditorGUILayout.BeginHorizontal();
            using (new EditorGUI.DisabledScope(!info.HasLast))
            {
                if (GUILayout.Button(new GUIContent("Clear sticky", info.HasLast ? "Forget the last value of this event type" : "This event type has no sticky value"),
                        EditorStyles.miniButton, GUILayout.ExpandWidth(false)))
                {
                    ClearSticky(_detail);
                    GUIUtility.ExitGUI();
                }
            }
            if (GUILayout.Button(new GUIContent("Publish test…", "Pick this type in the test publisher below"), EditorStyles.miniButton, GUILayout.ExpandWidth(false)))
            {
                _pubOpen = true;
                SetPublisherType(info.EventType);
            }
            bool known = _typeLookup.TryGetValue(info.EventType, out EventTypeInfo typeInfo);
            using (new EditorGUI.DisabledScope(!known || typeInfo.Script.State == 3))
            {
                if (GUILayout.Button("Open script", EditorStyles.miniButton, GUILayout.ExpandWidth(false))) OpenScript(typeInfo);
            }
            GUILayout.FlexibleSpace();
            EditorGUILayout.EndHorizontal();
            EditorGUILayout.EndScrollView();
        }

        private void ClearSticky(ChannelRow channel)
        {
            Type type = channel.Info.EventType;
            if (!EditorUtility.DisplayDialog("Clear sticky event",
                    "Forget the last sticky " + type.Name + "? Listeners that subscribe later with replayLast no longer receive it. This cannot be undone.",
                    "Clear", "Cancel"))
                return;
            try
            {
                typeof(IEventBus).GetMethod("ClearLast").MakeGenericMethod(type).Invoke(channel.Bus, null);
                SetStatus("Cleared the sticky value of " + type.Name + ".");
            }
            catch (Exception ex)
            {
                SetStatus("Could not clear " + type.Name + ": " + (ex.InnerException ?? ex).Message, MessageType.Error);
            }
            _subsDirty = true;
        }

        private void ClearAllSticky()
        {
            int count = 0;
            for (int i = 0; i < _channels.Count; i++)
                if (_channels[i].Info.HasLast) count++;
            if (!EditorUtility.DisplayDialog("Clear all sticky events",
                    "Forget the last sticky value of " + count + " event types? Listeners that subscribe later with replayLast no longer receive them. This cannot be undone.",
                    "Clear all", "Cancel"))
                return;
            for (int i = 0; i < _buses.Count; i++)
            {
                try { _buses[i].ClearAllLast(); }
                catch (Exception ex) { Debug.LogException(ex); }
            }
            _subsDirty = true;
            SetStatus("Cleared the sticky values of " + count + " event types.");
        }

        // ================================================================ catalog

        private void DrawCatalogToolbar()
        {
            GameCoreEditorUI.BeginToolbar();
            bool open = GameCoreEditorUI.ToolbarToggle(_newOpen, "New event…", 0f, "Generate a new readonly struct event script");
            GUILayout.FlexibleSpace();
            GUILayout.Label(_catalogView.Count + " of " + _types.Count + " event types", EditorStyles.miniLabel, GUILayout.ExpandWidth(false));
            GameCoreEditorUI.EndToolbar();
            if (open != _newOpen)
            {
                _newOpen = open;
                GameCoreEditorUI.Repaint();
                GUIUtility.ExitGUI();
            }
        }

        private void DrawCatalog()
        {
            if (_newOpen) DrawNewEventForm();

            float width = GameCoreEditorUI.PaneWidth;
            bool showNamespace = width >= 620f;
            bool showAssembly = width >= 760f;
            Rect header = GameCoreEditorUI.HeaderRow();
            GameCoreEditorUI.TakeRight(ref header, 13f + 50f);
            if (showAssembly) CatalogHeader(GameCoreEditorUI.TakeRight(ref header, 140f), "Assembly", 2);
            if (showNamespace) CatalogHeader(GameCoreEditorUI.TakeRight(ref header, 150f), "Namespace", 1);
            CatalogHeader(GameCoreEditorUI.TakeLeft(ref header, Mathf.Min(220f, header.width * 0.45f)), "Event", 0);
            GUI.Label(header, "Fields", GameCoreEditorUI.HeaderLabel);

            _catalogScroll = EditorGUILayout.BeginScrollView(_catalogScroll, GUILayout.ExpandHeight(true));
            if (_catalogView.Count == 0)
                GUILayout.Label(_types.Count == 0
                    ? "This project declares no event yet.\nClick \"New event…\" to generate a struct that implements IEvent."
                    : "No event type matches the search.", GameCoreEditorUI.EmptyState);
            for (int i = 0; i < _catalogView.Count; i++)
                DrawCatalogRow(i, _catalogView[i], showNamespace, showAssembly);
            EditorGUILayout.EndScrollView();
        }

        private void CatalogHeader(Rect rect, string text, int column)
        {
            if (!GameCoreEditorUI.SortHeader(rect, text, _catalogSort == column, _catalogAscending)) return;
            if (_catalogSort == column) _catalogAscending = !_catalogAscending;
            else
            {
                _catalogSort = column;
                _catalogAscending = true;
            }
        }

        private void DrawCatalogRow(int index, EventTypeInfo info, bool showNamespace, bool showAssembly)
        {
            Rect full = GUILayoutUtility.GetRect(10f, GameCoreEditorUI.RowHeight, GUILayout.ExpandWidth(true));
            Event e = Event.current;
            if (GameCoreEditorUI.RowContextClick(full))
            {
                _catalogSelected = info.Type;
                ShowTypeMenu(info.Type);
                return;
            }

            // Cheap lookup by file name for a few rows per frame; the slower search inside other files runs when "Open" is clicked.
            if (info.Script.State == 0 && _scriptBudget > 0 && e.type == EventType.Layout)
            {
                _scriptBudget--;
                FindScriptByName(info);
            }

            PaintRow(full, index, info.Type == _catalogSelected);
            Rect r = full;
            using (new EditorGUI.DisabledScope(info.Script.State == 3))
            {
                if (MiniButton(GameCoreEditorUI.TakeRight(ref r, 50f), "Open",
                        info.Script.State == 3 ? "No script in the project declares struct " + info.Name : "Open the script that declares this event"))
                    OpenScript(info);
            }
            if (showAssembly) GUI.Label(GameCoreEditorUI.TakeRight(ref r, 140f), info.Assembly, GameCoreEditorUI.RowLabelMuted);
            if (showNamespace) GUI.Label(GameCoreEditorUI.TakeRight(ref r, 150f), info.Namespace, GameCoreEditorUI.RowLabelMuted);
            GUI.Label(GameCoreEditorUI.TakeLeft(ref r, Mathf.Min(220f, r.width * 0.45f)), new GUIContent(info.Name, info.Type.FullName), BoldRow);
            GUI.Label(r, new GUIContent(info.Fields, info.Fields), GameCoreEditorUI.RowLabelMuted);

            if (e.type == EventType.MouseDown && e.button == 0 && full.Contains(e.mousePosition))
            {
                _catalogSelected = info.Type;
                SetPublisherType(info.Type);
                if (e.clickCount == 2) OpenScript(info);
                GUI.FocusControl(null);
                e.Use();
            }
        }

        private static bool FindScriptByName(EventTypeInfo info)
        {
            try
            {
                string[] guids = AssetDatabase.FindAssets(info.Name + " t:MonoScript");
                for (int i = 0; i < guids.Length; i++)
                {
                    var script = AssetDatabase.LoadAssetAtPath<MonoScript>(AssetDatabase.GUIDToAssetPath(guids[i]));
                    if (script != null && SourceDeclaresStruct(script.text, info.Name, out int line))
                    {
                        info.Script.Script = script;
                        info.Script.Line = line;
                        info.Script.State = 1;
                        return true;
                    }
                }
            }
            catch (Exception)
            {
                // Fall through to "not found by name".
            }
            info.Script.State = 2;
            return false;
        }

        /// <summary>Events are often declared inside a file with another name: scan the source files of the declaring assembly.</summary>
        private static bool FindScriptInAssembly(EventTypeInfo info)
        {
            try
            {
                foreach (UnityEditor.Compilation.Assembly assembly in
                         UnityEditor.Compilation.CompilationPipeline.GetAssemblies(UnityEditor.Compilation.AssembliesType.Editor))
                {
                    if (assembly.name != info.Assembly) continue;
                    string[] files = assembly.sourceFiles;
                    for (int i = 0; i < files.Length; i++)
                    {
                        var script = AssetDatabase.LoadAssetAtPath<MonoScript>(files[i]);
                        if (script == null) continue;
                        string text = script.text;
                        if (text.IndexOf(info.Name, StringComparison.Ordinal) < 0 || !SourceDeclaresStruct(text, info.Name, out int line)) continue;
                        info.Script.Script = script;
                        info.Script.Line = line;
                        info.Script.State = 1;
                        return true;
                    }
                }
            }
            catch (Exception)
            {
                // Treated as not found.
            }
            info.Script.State = 3;
            return false;
        }

        private void OpenScript(EventTypeInfo info)
        {
            if (info == null) return;
            if (info.Script.State == 0) FindScriptByName(info);
            if (info.Script.State == 2) FindScriptInAssembly(info);
            if (info.Script.State == 1 && info.Script.Script != null)
            {
                AssetDatabase.OpenAsset(info.Script.Script, info.Script.Line);
                SetStatus("Opened " + AssetDatabase.GetAssetPath(info.Script.Script) + " at line " + info.Script.Line + ".");
            }
            else
            {
                info.Script.State = 3;
                SetStatus("No script in the project declares struct " + info.Name + " (it may come from a precompiled assembly).", MessageType.Warning);
            }
        }

        // ================================================================ new event form

        private List<(string type, string name)> CollectNewFields()
        {
            var fields = new List<(string type, string name)>(MaxNewFields);
            for (int i = 0; i < MaxNewFields; i++)
                fields.Add((FieldTypeNames[Mathf.Clamp(_newFieldTypes[i], 0, FieldTypeNames.Length - 1)], _newFieldNames[i] ?? ""));
            return fields;
        }

        private void DrawNewEventForm()
        {
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            float previousLabelWidth = EditorGUIUtility.labelWidth;
            EditorGUIUtility.labelWidth = 76f;
            EditorGUILayout.BeginHorizontal();
            _newName = EditorGUILayout.TextField(new GUIContent("Name", "\"Event\" is appended when missing"), _newName);
            _newNamespace = EditorGUILayout.TextField("Namespace", _newNamespace);
            EditorGUILayout.EndHorizontal();
            EditorGUILayout.BeginHorizontal();
            _newFolder = EditorGUILayout.TextField(new GUIContent("Folder", "Folder inside Assets; it is created when missing"), _newFolder);
            bool pick = GUILayout.Button(new GUIContent("…", "Pick a folder"), EditorStyles.miniButton, GUILayout.Width(26f));
            EditorGUILayout.EndHorizontal();
            EditorGUIUtility.labelWidth = previousLabelWidth;

            for (int row = 0; row < MaxNewFields / 2; row++)
            {
                EditorGUILayout.BeginHorizontal();
                for (int column = 0; column < 2; column++)
                {
                    int i = row * 2 + column;
                    GUILayout.Label("Field " + (i + 1), GameCoreEditorUI.RowLabelMuted, GUILayout.Width(48f), GUILayout.Height(18f));
                    _newFieldTypes[i] = EditorGUILayout.Popup(_newFieldTypes[i], FieldTypeNames, GUILayout.Width(92f));
                    _newFieldNames[i] = EditorGUILayout.TextField(_newFieldNames[i], GUILayout.MinWidth(40f));
                }
                EditorGUILayout.EndHorizontal();
            }

            string typeName = SanitizeEventName(_newName);
            string folder = (_newFolder ?? "").Replace('\\', '/').TrimEnd('/');
            string path = folder + "/" + typeName + ".cs";
            List<(string type, string name)> fields = CollectNewFields();
            string error = ValidateNewEvent(_newName, folder, fields);
            if (error == null && File.Exists(path)) error = path + " already exists. Pick another name; this tool never overwrites a file.";
            if (error == null && TypeNameExists(typeName)) error = "An event called " + typeName + " already exists in this project.";

            EditorGUILayout.BeginHorizontal();
            Color previous = GUI.contentColor;
            if (error != null) GUI.contentColor = new Color(1f, 0.78f, 0.35f);
            GUILayout.Label(new GUIContent(error ?? "Creates " + path, error ?? path), GameCoreEditorUI.RowLabel, GUILayout.MinWidth(40f), GUILayout.Height(18f));
            GUI.contentColor = previous;
            bool create;
            using (new EditorGUI.DisabledScope(error != null))
                create = GUILayout.Button(new GUIContent("Create script", error ?? "Write " + path), EditorStyles.miniButton, GUILayout.Width(92f));
            bool cancel = GUILayout.Button("Close", EditorStyles.miniButton, GUILayout.Width(54f));
            EditorGUILayout.EndHorizontal();
            EditorGUILayout.EndVertical();

            if (pick)
            {
                string picked = EditorUtility.OpenFolderPanel("Folder for the event script", "Assets", "");
                if (!string.IsNullOrEmpty(picked))
                {
                    picked = picked.Replace('\\', '/');
                    string dataPath = Application.dataPath.Replace('\\', '/');
                    if (picked == dataPath || picked.StartsWith(dataPath + "/", StringComparison.OrdinalIgnoreCase))
                        _newFolder = "Assets" + picked.Substring(dataPath.Length);
                    else
                        SetStatus("The folder must be inside this project's Assets folder.", MessageType.Warning);
                }
                GUIUtility.ExitGUI();
            }
            if (create)
            {
                CreateEventScript(typeName, folder, path, fields);
                GUIUtility.ExitGUI();
            }
            if (cancel)
            {
                _newOpen = false;
                GUIUtility.ExitGUI();
            }
        }

        private bool TypeNameExists(string typeName)
        {
            for (int i = 0; i < _types.Count; i++)
                if (_types[i].Name == typeName && _types[i].Namespace == (_newNamespace ?? "").Trim()) return true;
            return false;
        }

        private void CreateEventScript(string typeName, string folder, string path, List<(string type, string name)> fields)
        {
            try
            {
                if (File.Exists(path))
                {
                    SetStatus(path + " already exists; nothing was written.", MessageType.Error);
                    return;
                }
                Directory.CreateDirectory(folder);
                File.WriteAllText(path, BuildEventSource(typeName, _newNamespace, fields));
                SavePrefs();
                AssetDatabase.ImportAsset(path);
                var asset = AssetDatabase.LoadAssetAtPath<MonoScript>(path);
                if (asset != null) EditorGUIUtility.PingObject(asset);
                _newName = "";
                for (int i = 0; i < MaxNewFields; i++) _newFieldNames[i] = "";
                SetStatus("Created " + path + ". It appears in the catalog after Unity has recompiled.");
            }
            catch (Exception ex)
            {
                SetStatus("Could not create " + path + ": " + ex.Message, MessageType.Error);
            }
        }

        // ================================================================ test publisher

        private void SetPublisherType(Type type)
        {
            _pendingPubType = type;
            _hasPendingPubType = true;
            GameCoreEditorUI.Repaint();
        }

        private static Dictionary<string, object> ValuesFor(Type type)
        {
            if (!s_publisherValues.TryGetValue(type, out Dictionary<string, object> values))
            {
                values = new Dictionary<string, object>();
                s_publisherValues[type] = values;
            }
            return values;
        }

        private void DrawPublisher()
        {
            GameCoreEditorUI.HorizontalLine();
            GameCoreEditorUI.BeginToolbar();
            bool open = GameCoreEditorUI.ToolbarToggle(_pubOpen, _pubOpen ? "▼ Test publisher" : "▶ Test publisher", 112f, "Publish an event by hand to test listeners");
            int current = -1;
            for (int i = 0; i < _types.Count && current < 0; i++)
                if (_types[i].Type == _pubType) current = i;
            int picked = EditorGUILayout.Popup(current, _typeNames, EditorStyles.toolbarPopup, GUILayout.MinWidth(90f), GUILayout.MaxWidth(240f));
            _pubSticky = GameCoreEditorUI.ToolbarToggle(_pubSticky, "Sticky", 0f, "Publish with sticky: true, so the bus keeps it as the last value");
            GUILayout.FlexibleSpace();
            using (new EditorGUI.DisabledScope(_pubType == null))
            {
                if (GameCoreEditorUI.ToolbarButton("Reset", 0f, "Reset the form to default values") && _pubType != null)
                    ValuesFor(_pubType).Clear();
            }
            bool canPublish = Application.isPlaying && _pubType != null;
            using (new EditorGUI.DisabledScope(!canPublish))
            {
                if (GameCoreEditorUI.ToolbarButton("▶ Publish", 0f, !Application.isPlaying
                        ? "Enter Play Mode to publish"
                        : (_pubType == null ? "Pick an event type first" : "Core.Events.Publish with the values below")))
                    Publish();
            }
            GameCoreEditorUI.EndToolbar();

            if (open != _pubOpen)
            {
                _pubOpen = open;
                SessionState.SetBool(Prefs + "PublisherOpen", open);
                GameCoreEditorUI.Repaint();
                GUIUtility.ExitGUI();
            }
            if (picked != current && picked >= 0 && picked < _types.Count)
            {
                SetPublisherType(_types[picked].Type);
                GUIUtility.ExitGUI();
            }

            if (!_pubOpen) return;
            if (_pubType == null || !_typeLookup.TryGetValue(_pubType, out EventTypeInfo info))
            {
                GUILayout.Label("Pick an event type in the popup above.", GameCoreEditorUI.WrapMini);
                return;
            }

            Dictionary<string, object> values = ValuesFor(_pubType);
            float previousLabelWidth = EditorGUIUtility.labelWidth;
            bool previousWide = EditorGUIUtility.wideMode;
            EditorGUIUtility.labelWidth = 150f;
            EditorGUIUtility.wideMode = true;
            GUILayout.Space(2f);
            if (info.Members.Count == 0)
                GUILayout.Label(info.Name + " has no public fields; it is published as an empty event.", GameCoreEditorUI.WrapMini);
            for (int i = 0; i < info.Members.Count; i++)
            {
                string name = info.Members[i].Key;
                values.TryGetValue(name, out object value);
                values[name] = DrawValueField(name, info.Members[i].Value, value);
            }
            GUILayout.Space(2f);
            EditorGUIUtility.labelWidth = previousLabelWidth;
            EditorGUIUtility.wideMode = previousWide;
        }

        private static object DrawValueField(string label, Type type, object value)
        {
            if (type == typeof(int)) return EditorGUILayout.IntField(label, value is int i ? i : 0);
            if (type == typeof(float)) return EditorGUILayout.FloatField(label, value is float f ? f : 0f);
            if (type == typeof(bool)) return EditorGUILayout.Toggle(label, value is bool b && b);
            if (type == typeof(string)) return EditorGUILayout.TextField(label, value as string ?? "");
            if (type == typeof(long)) return EditorGUILayout.LongField(label, value is long l ? l : 0L);
            if (type == typeof(double)) return EditorGUILayout.DoubleField(label, value is double d ? d : 0d);
            if (type == typeof(Vector2)) return EditorGUILayout.Vector2Field(label, value is Vector2 v2 ? v2 : Vector2.zero);
            if (type == typeof(Vector3)) return EditorGUILayout.Vector3Field(label, value is Vector3 v3 ? v3 : Vector3.zero);
            if (type == typeof(Color)) return EditorGUILayout.ColorField(label, value is Color c ? c : Color.white);
            if (type.IsEnum)
            {
                Enum current = value != null && value.GetType() == type ? (Enum)value : (Enum)Enum.ToObject(type, 0);
                return type.IsDefined(typeof(FlagsAttribute), false) ? EditorGUILayout.EnumFlagsField(label, current) : EditorGUILayout.EnumPopup(label, current);
            }
            if (typeof(UnityEngine.Object).IsAssignableFrom(type))
                return EditorGUILayout.ObjectField(label, value as UnityEngine.Object, type, true);

            using (new EditorGUI.DisabledScope(true))
                EditorGUILayout.TextField(new GUIContent(label, FriendlyTypeName(type) + " cannot be edited here; the default value is published"), "default(" + FriendlyTypeName(type) + ")");
            return null;
        }

        private void Publish()
        {
            if (_pubType == null) return;
            ServiceContainer root = GameCoreContext.RootContainer;
            IEventBus bus = null;
            try
            {
                if (root != null) root.TryResolve<IEventBus>(out bus);
            }
            catch (Exception)
            {
                bus = null;
            }
            if (bus == null)
            {
                SetStatus("No IEventBus is available. GameCore must be booted (GameCoreRoot in the scene) to publish.", MessageType.Error);
                return;
            }

            try
            {
                object boxed = CreateEvent(_pubType, ValuesFor(_pubType));
                PublishBoxed(bus, boxed, _pubSticky);
                _subsDirty = true;
                SetStatus("Published " + _pubType.Name + (_pubSticky ? " (sticky)" : "") + " at frame " + Time.frameCount + ".");
            }
            catch (Exception ex)
            {
                Exception inner = ex is TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
                Debug.LogException(inner);
                SetStatus("Publishing " + _pubType.Name + " failed: " + inner.Message, MessageType.Error);
            }
        }

        // ================================================================ menu items

        [MenuItem("GameCore/Events/Event Monitor (Hub)", false, 24)]
        private static void OpenInHub() => GameCoreDashboardWindow.Open("core.events");

        [MenuItem("GameCore/Events/Event Monitor (Window)", false, 25)]
        private static void OpenInWindow() => GameCoreToolWindow.Open<EventsDashboardTab>("GameCore Events", new Vector2(760f, 480f));
    }
}
#endif
