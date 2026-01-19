using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;

namespace b7
{
    public sealed class Version : IEquatable<Version>
    {
        public Version(int versionNumber) { Major = (Number = versionNumber) >> 24; Minor = (versionNumber >> 16) & 255; Patch = (versionNumber >> 8) & 255; Build = versionNumber & 255; }
        public bool Equals(Version other) => other is not null && other.Number == Number;
        public override bool Equals(object obj) => Equals(obj as Version);
        public override int GetHashCode() => Number;
        public override string ToString() => $"{Major}.{Minor}.{Patch}.{Build}";
        public int Number { get; } public int Major { get; } public int Minor { get; } public int Patch { get; } public int Build { get; }
    }
    public sealed class Biotin
    {
        public readonly string Location;
        public Biotin(string location) => Location = location;
        public Biotin HydrateWith(ObjectFileFormat reader) { Relocatable = reader.Read(this); return this; }
        public Biotin PersistWith(ObjectFileFormat writer) { writer.Save(this); return this; }
        public (int[], object[]) Relocatable { get; private set; }
    }
    public sealed class Loader
    {
        public readonly Executive Executive; public readonly ObjectFileFormat ReaderWriter;
        public Loader(Executive executive) => ReaderWriter = (Executive = executive).GetObjectFileFormat();
        public void Resolve((int[], object[]) relocatable, object[] sofar)
        {
            static int TypeSlot(object[] d, string alias, int startAt) { var at = startAt; while (at < d.Length) if (Equals(d[at], alias)) break; else at++; return at < d.Length ? at : -1; }
            var code = relocatable.Item1; var data = relocatable.Item2; var symbols = code[code[4] + 5];
            int at = -1, msep, eq, sl; string dependency;
            foreach (var datum in data)
            {
                if (symbols <= ++at && datum is string s && (s.StartsWith('@') || s.StartsWith('&')) && ((msep = s.IndexOf('/')) > 0 || s.Contains("::") || s.IndexOf('.') > 1))
                {
                    if (msep > 1)
                    {
                        Address import;
                        dependency = (eq = s.IndexOf('=')) > 0 ? s.Substring(eq + 1, msep - eq - 1) : s.Substring(1, msep - 1);
                        if (!Executive.Solved.ContainsKey(dependency))
                        {
                            var biotin = new Biotin(dependency).HydrateWith(ReaderWriter);
                            Executive.Load(biotin.Relocatable);
                        }
                        if (s.StartsWith('@') && eq > 1 && (sl = s.IndexOf('/')) > eq + 1 && (import = Executive.Solved[dependency].AddressOf(s.Substring(sl + 1))) != null && import.At < sofar.Length)
                        {
                            if (sofar[import.At] is Executive.Method)
                            {
                                data[at - symbols] = sofar[import.At];
                            }
                        }
                    }
                    else
                    {
                        if (s.StartsWith('@'))
                        {
                            if (!s.Contains("#"))
                            {
                                string typeOrAlias = s.Substring(1), typeOrMemberName;
                                var alias = (eq = typeOrAlias.IndexOf('=')) > 0 ? typeOrAlias.Substring(0, eq) : typeOrAlias.Substring(typeOrAlias.LastIndexOf('.') + 1);
                                typeOrMemberName = eq > 0 ? typeOrAlias.Substring(eq + 1) : typeOrAlias;
                                if (typeOrMemberName.IndexOf('.') > 0)
                                {
                                    Executive.AddKnownType(typeOrMemberName, data[at - symbols] = Executive.GetType(typeOrMemberName) ?? throw new InvalidOperationException($"Type not found: {typeOrMemberName}"));
                                    data[at] = $"@{alias}";
                                }
                                else
                                {
                                    var slot = TypeSlot(data, $"@{typeOrMemberName}", symbols);
                                    if (slot >= 0)
                                    {
                                        data[at - symbols] = data[slot - symbols];
                                        data[at] = $"@{alias}";
                                    }
                                    else throw new InvalidOperationException($"Invalid member alias: {typeOrAlias}");
                                }
                            }
                            else
                            {
                                var memberName = s.Substring(s.IndexOf("::") + 2);
                                memberName = memberName.Substring(0, memberName.IndexOf('#'));
                                var alias = $"{s.Substring(0, s.IndexOf("::"))}";
                                var slot = TypeSlot(data, alias, symbols);
                                if (slot >= 0)
                                {
                                    var hint = s.Substring(s.IndexOf('#') + 1);
                                    var argc = int.Parse(hint.Substring(0, hint.IndexOf(':')));
                                    var args = hint.Substring(hint.IndexOf(':') + 1).Split(',').Select(t => (Type)Executive.GetKnownType(t)).ToArray();
                                    var type = Executive.AsType(data[slot - symbols]) ?? throw new InvalidOperationException($"Not a type at data slot {slot - symbols}: {data[slot - symbols]}");
                                    var member = Executive.GetMember(type, memberName, args) ?? throw new InvalidOperationException($"Member not found: {memberName}");
                                    data[at - symbols] = Executive.GetTypeMember(type, member, argc) ?? throw new InvalidOperationException($"Unsupported type and/or member (type={type}, member={member})");
                                    data[at] = $"{alias}::{memberName}";
                                }
                                else throw new InvalidOperationException($"Invalid member name: {memberName}");
                            }
                        }
                    }
                }
            }
        }
    }
    public class ObjectFileFormat
    {
        public (int[], object[]) Read(Biotin biotin)
        {
            var content = File.ReadAllText(biotin.Location);
            return default;
        }
        public void Save(Biotin biotin) => throw new NotImplementedException();
    }
    public class Executive
    {
        public class Member { public readonly bool Static; protected Member(bool @static) => Static = @static; }
        public sealed class Method : Member { public readonly Delegate Lambda; public readonly int Args; public readonly bool HasResult; public Method(Delegate lambda, int args, bool @static, bool hasResult) : base(@static) { Lambda = lambda; Args = args; HasResult = hasResult; } }
        public abstract class Iterator : IEnumerator<object>
        {
            protected readonly Executive executive; protected object current = default; protected int at = -1;
            protected Iterator(Executive executive) => this.executive = executive;
            public virtual void Dispose() { current = default; at = int.MinValue; }
            public abstract bool MoveNext();
            public object Current => current;
            object IEnumerator.Current => Current;
            void IEnumerator.Reset() => throw new NotSupportedException();
        }
        public sealed class MadeIterator : Iterator
        {
            private readonly IEnumerable<object> source; private readonly object state; private readonly int aggregate; private IEnumerator<object> enumerator;
            public MadeIterator(Executive executive, IEnumerable<object> source, object state, int aggregate) : base(executive) { this.source = source; this.state = state; this.aggregate = aggregate; }
            public override bool MoveNext()
            {
                int t = executive.Vm.T, b = executive.Vm.B, f = executive.Vm.F; object value = Void;
                if (at < 0) { if (int.MinValue < at) { var e = source.GetEnumerator(); if (ReferenceEquals(value = executive.Back(aggregate, state, value, Void), Void)) throw new InvalidOperationException("Invalid iterator"); enumerator = e; at++; } else throw new ObjectDisposedException("Disposed iterator"); }
                if (!ReferenceEquals(value = 0 < at ? current : value, Out))
                    while (enumerator.MoveNext())
                    {
                        var item = enumerator.Current;
                        if (ReferenceEquals(value = executive.Back(aggregate, state, value, item), In)) { at++; continue; }
                        else if (ReferenceEquals(value, Out)) { at++; break; }
                        else if (!ReferenceEquals(value, Void)) { current = value; at++; executive.Vm.T = t; executive.Vm.B = b; executive.Vm.F = f; return true; }
                        else { Dispose(); throw new InvalidOperationException("Invalid iterator"); }
                    }
                Dispose();
                executive.Vm.T = t; executive.Vm.B = b; executive.Vm.F = f;
                return false;
            }
        }
        public sealed class WhenIterator : Iterator
        {
            private readonly IEnumerable<object> source; private object state; private readonly int predicate; private IEnumerator<object> enumerator;
            public WhenIterator(Executive executive, IEnumerable<object> source, object state, int predicate) : base(executive) { this.source = source; this.state = state; this.predicate = predicate; }
            public override bool MoveNext()
            {
                int t = executive.Vm.T, b = executive.Vm.B, f = executive.Vm.F; object value;
                if (at < 0) { if (int.MinValue < at) { var e = source.GetEnumerator(); state = !ReferenceEquals(value = executive.Back(predicate, state, Void, at), Void) ? value : throw new InvalidOperationException("Invalid iterator"); enumerator = e; at++; } else throw new ObjectDisposedException("Disposed iterator"); }
                if (!ReferenceEquals(state, Out))
                    while (enumerator.MoveNext())
                    {
                        var item = enumerator.Current;
                        if (ReferenceEquals(value = executive.Back(predicate, state, item, at), In)) { at++; continue; }
                        else if (ReferenceEquals(value, Out)) { at++; break; }
                        else if (value is bool p) { if (p) { current = item; at++; executive.Vm.T = t; executive.Vm.B = b; executive.Vm.F = f; return true; } else { at++; continue; } }
                        else { Dispose(); throw new InvalidOperationException("Invalid iterator"); }
                    }
                Dispose();
                executive.Vm.T = t; executive.Vm.B = b; executive.Vm.F = f;
                return false;
            }
        }
        public sealed class IntoIterator : Iterator
        {
            private readonly IEnumerable<object> source; private object state; private readonly int projector; private IEnumerator<object> enumerator;
            public IntoIterator(Executive executive, IEnumerable<object> source, object state, int projector) : base(executive) { this.source = source; this.state = state; this.projector = projector; }
            public override bool MoveNext()
            {
                int t = executive.Vm.T, b = executive.Vm.B, f = executive.Vm.F; object value;
                if (at < 0) { if (int.MinValue < at) { var e = source.GetEnumerator(); state = !ReferenceEquals(value = executive.Back(projector, state, Void, at), Void) ? value : throw new InvalidOperationException("Invalid iterator"); enumerator = e; at++; } else throw new ObjectDisposedException("Disposed iterator"); }
                if (!ReferenceEquals(state, Out))
                    while (enumerator.MoveNext())
                    {
                        var item = enumerator.Current;
                        if (ReferenceEquals(value = executive.Back(projector, state, item, at), In)) { at++; continue; }
                        else if (ReferenceEquals(value, Out)) { at++; break; }
                        else if (!ReferenceEquals(value, Void)) { current = value; at++; executive.Vm.T = t; executive.Vm.B = b; executive.Vm.F = f; return true; }
                        else { Dispose(); throw new InvalidOperationException("Invalid iterator"); }
                    }
                Dispose();
                executive.Vm.T = t; executive.Vm.B = b; executive.Vm.F = f;
                return false;
            }
        }
        public sealed class MadeEnumerable : IEnumerable<object>, IEnumerable
        {
            private readonly Executive executive; private readonly IEnumerable<object> source; private readonly object state; private readonly int aggregate;
            public MadeEnumerable(Executive executive, IEnumerable<object> source, object state, int aggregate) { this.executive = executive; this.source = source; this.state = state; this.aggregate = aggregate; }
            public IEnumerator<object> GetEnumerator() => new MadeIterator(executive, source, state, aggregate);
            IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        }
        public sealed class WhenEnumerable : IEnumerable<object>, IEnumerable
        {
            private readonly Executive executive; private readonly IEnumerable<object> source; private readonly object state; private readonly int predicate;
            public WhenEnumerable(Executive executive, IEnumerable<object> source, object state, int predicate) { this.executive = executive; this.source = source; this.state = state; this.predicate = predicate; }
            public IEnumerator<object> GetEnumerator() => new WhenIterator(executive, source, state, predicate);
            IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        }
        public sealed class IntoEnumerable : IEnumerable<object>, IEnumerable
        {
            private readonly Executive executive; private readonly IEnumerable<object> source; private readonly object state; private readonly int projector;
            public IntoEnumerable(Executive executive, IEnumerable<object> source, object state, int projector) { this.executive = executive; this.source = source; this.state = state; this.projector = projector; }
            public IEnumerator<object> GetEnumerator() => new IntoIterator(executive, source, state, projector);
            IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        }
        public const int MinStackSize = 4;
        public static readonly object Void = typeof(void), In = new(), Out = new();
        public readonly Dictionary<string, object> KnownTypes = new(); public readonly Dictionary<string, Module> Solved = new(); public readonly Dictionary<Guid, Module> Linked = new(); public readonly List<Module> Loaded = new(); public readonly Loader Loader; public readonly VM Vm;
        public int[] C = []; public long[] R = new long[MinStackSize]; public object[] S = new object[MinStackSize], D = []; public Delegate[] M = [];
        private static Delegate Lambda(Type type, MethodInfo methodInfo)
        {
            bool @static = methodInfo.IsStatic, action = methodInfo.ReturnType == typeof(void), value = !action && methodInfo.ReturnType.IsValueType;
            var argTypes = methodInfo.GetParameters().Select(arg => arg.ParameterType).ToArray();
            var formals = Enumerable.Range(0, argTypes.Length + 1).Select((_, at) => Expression.Parameter(typeof(object), $"a{at}")).ToArray();
            var actuals = Enumerable.Range(0, formals.Length).Select((arg, at) => 0 < at ? Expression.Convert(formals[at], argTypes[at - 1]) : !@static ? Expression.Convert(formals[0], type) : null).ToArray();
            var body = (Expression)Expression.Call(!@static ? actuals[0] : null, methodInfo, actuals.Skip(1).ToArray());
            body = value ? Expression.Convert(body, typeof(object)) : body;
            LambdaExpression lambda;
            Delegate method = null;
            switch (formals.Length)
            {
                case 0:
                    lambda = action ? Expression.Lambda<Action>(body, formals) : Expression.Lambda<Func<object>>(body, formals);
                    method = lambda.Compile();
                    break;
                case 1:
                    lambda = action ? Expression.Lambda<Action<object>>(body, formals) : Expression.Lambda<Func<object, object>>(body, formals);
                    method = lambda.Compile();
                    break;
                case 2:
                    lambda = action ? Expression.Lambda<Action<object, object>>(body, formals) : Expression.Lambda<Func<object, object, object>>(body, formals);
                    method = lambda.Compile();
                    break;
                case 3:
                    lambda = action ? Expression.Lambda<Action<object, object, object>>(body, formals) : Expression.Lambda<Func<object, object, object, object>>(body, formals);
                    method = lambda.Compile();
                    break;
                case 4:
                    lambda = action ? Expression.Lambda<Action<object, object, object, object>>(body, formals) : Expression.Lambda<Func<object, object, object, object, object>>(body, formals);
                    method = lambda.Compile();
                    break;
                case 5:
                    lambda = action ? Expression.Lambda<Action<object, object, object, object, object>>(body, formals) : Expression.Lambda<Func<object, object, object, object, object, object>>(body, formals);
                    method = lambda.Compile();
                    break;
                case 6:
                    lambda = action ? Expression.Lambda<Action<object, object, object, object, object, object>>(body, formals) : Expression.Lambda<Func<object, object, object, object, object, object, object>>(body, formals);
                    method = lambda.Compile();
                    break;
                case 7:
                    lambda = action ? Expression.Lambda<Action<object, object, object, object, object, object, object>>(body, formals) : Expression.Lambda<Func<object, object, object, object, object, object, object, object>>(body, formals);
                    method = lambda.Compile();
                    break;
                case 8:
                    lambda = action ? Expression.Lambda<Action<object, object, object, object, object, object, object, object>>(body, formals) : Expression.Lambda<Func<object, object, object, object, object, object, object, object, object>>(body, formals);
                    method = lambda.Compile();
                    break;
                case 9:
                    lambda = action ? Expression.Lambda<Action<object, object, object, object, object, object, object, object, object>>(body, formals) : Expression.Lambda<Func<object, object, object, object, object, object, object, object, object, object>>(body, formals);
                    method = lambda.Compile();
                    break;
                case 10:
                    lambda = action ? Expression.Lambda<Action<object, object, object, object, object, object, object, object, object, object>>(body, formals) : Expression.Lambda<Func<object, object, object, object, object, object, object, object, object, object, object>>(body, formals);
                    method = lambda.Compile();
                    break;
                case 11:
                    lambda = action ? Expression.Lambda<Action<object, object, object, object, object, object, object, object, object, object, object>>(body, formals) : Expression.Lambda<Func<object, object, object, object, object, object, object, object, object, object, object, object>>(body, formals);
                    method = lambda.Compile();
                    break;
                case 12:
                    lambda = action ? Expression.Lambda<Action<object, object, object, object, object, object, object, object, object, object, object, object>>(body, formals) : Expression.Lambda<Func<object, object, object, object, object, object, object, object, object, object, object, object, object>>(body, formals);
                    method = lambda.Compile();
                    break;
                case 13:
                    lambda = action ? Expression.Lambda<Action<object, object, object, object, object, object, object, object, object, object, object, object, object>>(body, formals) : Expression.Lambda<Func<object, object, object, object, object, object, object, object, object, object, object, object, object, object>>(body, formals);
                    method = lambda.Compile();
                    break;
                case 14:
                    lambda = action ? Expression.Lambda<Action<object, object, object, object, object, object, object, object, object, object, object, object, object, object>>(body, formals) : Expression.Lambda<Func<object, object, object, object, object, object, object, object, object, object, object, object, object, object, object>>(body, formals);
                    method = lambda.Compile();
                    break;
                case 15:
                    lambda = action ? Expression.Lambda<Action<object, object, object, object, object, object, object, object, object, object, object, object, object, object, object>>(body, formals) : Expression.Lambda<Func<object, object, object, object, object, object, object, object, object, object, object, object, object, object, object, object>>(body, formals);
                    method = lambda.Compile();
                    break;
                default: break;
            }
            return method;
        }
        private static (int[], object[]) Boot(int k) => ([VM.JUMP, 7, VM.VERSION, -1, 14, 0, -VM.VERSION, Math.Max(MinStackSize, k), VM.INIT, VM.VARS, 0, VM.INT, 0, '@', -1, VM.DONE, 0, 0, 4, 4, 0, 1, 2, 3], [Guid.NewGuid(), string.Empty, null, null, "@#", "@$", "@%", "@&"]);
        internal static object Value(int type, int size, ref int ci) => null;
        protected Executive(VM v, int k = 0) : this(v, Boot(k)) { }
        protected Executive(VM v, (int[], object[]) bootModule) { Loader = new Loader(this); Vm = v; Load(bootModule); }
        public static (int[], object[]) Kernel(string name, int k = 0) => ([VM.JUMP, 7, VM.VERSION, -1, 14, 0, -VM.VERSION, Math.Max(MinStackSize, k), VM.INIT, VM.VARS, 0, VM.INT, 0, '@', -1, VM.DONE, 0, 0, 7, 7, 0, 1, 2, 3, 4, 5, 6], [Guid.NewGuid(), name, null, null, null, null, null, "@#", "@$", "@%", "@&", "@System.Int32", "@System.String", "@Int32::Parse#1:System.String"]);
        public static Module Create(VM vm, (int[], object[]) kernel, int k = 0) => new Executive(vm, k).Load(kernel);
        public Moniker NameOf(int address, bool isData = false) { Moniker name = null; var found = Loaded.FirstOrDefault(module => (name = module.NameOf(address, isData)) != null); return found != null ? name : null; }
        public Address AddressOf(string name, bool isData = false) { var msep = (name = name.Replace("::", "/")).IndexOf('/'); string moduleId = string.Empty, moduleNameOrId = (msep == 33 && name[0] == '#' && Guid.TryParse(moduleId = name.Substring(1, 32), out _)) || (name[0] != '#' && msep > 0) ? name.Substring(0, msep) : string.Empty, localName = Module.LocalName(name); return moduleId.Length > 0 && Linked.TryGetValue(Guid.Parse(moduleId), out var module) ? module.AddressOf(localName, isData) : moduleNameOrId.Length > 0 && Solved.TryGetValue(moduleNameOrId, out module) ? module.AddressOf(localName, isData) : null; }
        public virtual ObjectFileFormat GetObjectFileFormat() => new ObjectFileFormat();
        public virtual void AddKnownType(string name, object knownType) { if (!KnownTypes.ContainsKey(name)) KnownTypes.Add(name, knownType); }
        public virtual object GetKnownType(string name) => KnownTypes.TryGetValue(name, out var found) ? found : null;
        public virtual object AsType(object loaderValue) => loaderValue as Type;
        public virtual object GetType(string loaderTypeName) => Type.GetType(loaderTypeName);
        public virtual object GetMember(object loaderType, string loaderMemberName, Type[] args) => ((Type)loaderType).GetMethod(loaderMemberName, BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static, args) ?? throw new InvalidOperationException($"Member not found: {loaderMemberName}");
        public virtual object GetTypeMember(object loaderType, object loaderMember, int argc) =>
            loaderType is Type type && loaderMember is MethodInfo methodInfo ?
            new Method(Lambda(type, methodInfo), argc, methodInfo.IsStatic, methodInfo.ReturnType != typeof(void))
            :
            null;
        public Module Load((int[], object[]) relocatable)
        {
            var code = relocatable.Item1; var data = relocatable.Item2; int at = C.Length, d = D.Length; Module module;
            Loader.Resolve(relocatable, D);
            Array.Resize(ref C, at + code.Length); Array.Resize(ref D, d + data.Length); Array.Resize(ref M, d + data.Length);
            code = code.ToArray(); data = data.ToArray();
            data[3] = module = new Module(this, at);
            Array.Copy(code, 0, C, at, code.Length); Array.Copy(data, 0, D, d, data.Length);
            if (module.RequiredVM <= Vm.Version.Number) { C[module.Base + 3] = Loaded.Count; C[module.Base + 5] = d; } else throw new InvalidOperationException($"Module \"{module.Name}\" requires VM version >= {new Version(module.RequiredVM)}");
            if (!ReferenceEquals(module.HasInit ? Call((module.IsBoot ? module.Boot() : module.Relocate(D, M, d)).Base, [new object[1] { module }]) : module.Relocate(D, M, d), module)) throw new InvalidOperationException($"Wrong module initialization state ({nameof(module.HasInit)}: {module.HasInit})");
            C[module.Base + 6] = -C[module.Base + 6];
            Solved.Add(module.Name, module); Linked.Add(module.Id, module); Loaded.Add(module);
            if (!ReferenceEquals(module.HasMain ? Call(module.Main.At, [new object[1] { module }]) : module, module)) throw new InvalidOperationException($"Wrong module entry point ({nameof(module.HasMain)}: {module.HasMain})");
            module.Version = new Version(module.VersionNumber);
            Forget();
            return module;
        }
        public void Incept(Module module) { if (module.RequiredStack > S.Length) { Array.Resize(ref R, module.RequiredStack); Array.Resize(ref S, module.RequiredStack); } }
        public object Call(int ip, params object[] args) => Vm.Call(this, ip, args);
        public object Back(int ip, params object[] args) => Vm.Back(this, ip, args);
        public void Forget() { Array.Fill(R, 0); Array.Fill(S, null); Vm.T = Vm.B = Vm.F = 0; }
    }
    public sealed class Moniker { public readonly string Id; public readonly bool IsData; public Moniker(string id, bool isData) { Id = id; IsData = isData; } }
    public sealed class Address { public readonly int At; public readonly bool IsData; public Address(int at, bool isData) { At = at; IsData = isData; } public bool IsFunction => !IsData; }
    public sealed class Module
    {
        private readonly Dictionary<string, Address> Addresses = new(); private readonly Dictionary<int, Moniker> DataNames = new(); private readonly Dictionary<int, Moniker> FuncNames = new(); private Address main;
        public readonly Executive Executive; public readonly int Base;
        internal Module Boot() { var ids = Idents; var at = -1; foreach (var id in ids) { var name = id.Substring(1); Addresses.Add(name, new(++at, true)); DataNames.Add(at, new(name, true)); } return this; }
        internal Module Relocate(object[] data, Delegate[] methods, int interop)
        {
            int start = Init, end = Symbols, symbols = end + 2, count = SymbolCount, idents = Data + DataSize, at = start, address, id, op;
            var c = Executive.C;
            Executive.Method mx;
            for (id = 0; id < count; id++)
            {
                string nameRef = (string)Executive.D[idents + id], name;
                bool isData = nameRef[0] == '@'; int msep, eq;
                if ((msep = nameRef.IndexOf('/')) > 0) { var dep = nameRef.Substring(1, msep - 1); dep = (eq = dep.IndexOf('=')) > 0 ? dep.Substring(eq + 1) : dep; address = Executive.C[symbols + id] = Executive.Solved[dep].AddressOf(LocalName(nameRef), isData).At; }
                else { address = Executive.C[symbols + id] += isData ? Data : Base; }
                name = nameRef.Substring(1);
                name = (eq = name.IndexOf('=')) > 0 ? name.Substring(0, eq) : name;
                Addresses.Add(name, new Address(address, isData));
                (isData ? DataNames : FuncNames).Add(address, new Moniker(name, isData));
            }
            while (at < end)
            {
                switch (op = c[at])
                {
                    case VM.READ: case VM.OVER: id = -c[++at]; c[at] = c[symbols + id]; at++; break;
                    case VM.CLRI: id = -c[++at]; methods[interop + id] = (mx = (Executive.Method)data[interop + id]).Lambda; c[at] = ((interop + id) << 16) + (mx.Args << 2) + (mx.HasResult ? 2 : 0) + 1 - (mx.Static ? 1 : 0); at++; break;
                    case VM.CALL: id = -c[at += 2]; c[at] = c[symbols + id]; at++; break;
                    case VM.FUNC: at += 3; break;
                    case VM.HOST:
                        switch (op = c[++at])
                        {
                            case VM.IS_NULL: case VM.IS_NOT_NULL: case VM.REGZ: case VM.LAST: /*OPER IS_NULL|IS_NOT_NULL, PUSH REGZ, DROP LAST*/at++; break;
                            case VM.FPTR: /*PUSH FPTR fn*/id = -c[++at]; c[at] = c[symbols + id]; at++; break;
                            case VM.IN: case VM.OUT: case VM.LIST: /*ENUM IN|OUT|LIST*/at++; break;
                            case VM.MADE: case VM.WHEN: case VM.INTO: /*ENUM MADE|WHEN|INTO*/id = -c[++at]; if (op != VM.MADE || id != 0) c[at] = c[symbols + id]; at++; break;
                            case VM.LONG: at += 3; break;
                            default: op = c[++at]; at += op + 1; break;
                        }
                        break;
                    case VM.IS_VOID: at++; break;
                    case VM.V_INC_I: case VM.V_DEC_I: case VM.V_ADD_I: case VM.V_SUB_I: case VM.I_EQU_V: case VM.I_LTH_V: case VM.I_LEQ_V: case VM.V_EQU_V: case VM.V_LTH_V: case VM.V_LEQ_V: at += 3; break;
                    case '+': case '-': case '*': case '/': case '%': at++; break;
                    default: if (op < VM.INIT) throw new InvalidOperationException($"Invalid op code ({op}) at {at}"); else at += VM.INIT < op ? 2 : 1; break;
                }
            }
            return this;
        }
        public static string LocalName(string name) { int msep; return (msep = name.IndexOf('/')) > 0 ? name.Substring(msep + 1) : name.StartsWith('@') || name.StartsWith('&') ? name.Substring(1) : name; }
        public Module(Executive executive, int at = 0) { Executive = executive; Base = at; }
        public Moniker NameOf(int address, bool isData = false) => DataNames.TryGetValue(address, out var name) && name.IsData == isData ? name : Executive.NameOf(address, isData);
        public Address AddressOf(string name, bool isData = false) => (name = name.Replace("::", "/")).IndexOf('/') > 0 ? Executive.AddressOf(name, isData) : Addresses.TryGetValue(name.StartsWith('/') ? name.Substring(1) : name, out var address) ? address : null;
        public int Init => Base + Executive.C[Base + 1] + 1; public int RequiredVM => Executive.C[Base + 2]; public int Index => Executive.C[Base + 3]; public Address Main => Interlocked.CompareExchange(ref main, Executive.AddressOf($"#{Id:N}::Main") is Address a && a.IsFunction ? a : null, null) ?? main;
        public int Symbols => Base + Executive.C[Base + 4] + 4; public int Data => Executive.C[Base + 5]; public int VersionNumber => Executive.C[Base + 6]; public int RequiredStack => Executive.C[Base + 7];
        public int SymbolCount => Executive.C[Symbols]; public int DataSize => Executive.C[Symbols + 1]; public bool HasInit => Executive.C[Base] == VM.JUMP && Executive.C[Init] == VM.INIT; public bool HasMain => Main != null;
        public IReadOnlyList<int> Ids => Executive.C.Skip(Symbols + 2).Take(SymbolCount).ToArray(); public IReadOnlyList<string> Idents => Executive.D.Skip(Data + DataSize).Take(SymbolCount).Cast<string>().ToList();
        public Guid Id => (Guid)Executive.D[Data]; public string Name => (string)Executive.D[Data + 1]; public Version Version { get; internal set; }
        public bool IsBoot => Index == 0; public bool IsKernel => Index == 1; public bool IsLoaded => VersionNumber > 0; public bool IsReady => Version != null && Version.Number == VersionNumber;
    }
    public sealed class VM
    {
        public delegate void Interop(ref Delegate method, ref object s0, int t);
        public const int
            VERSION = 0x7B,

            NULL = -1, INIT = 0, READ = 1, OVER = 2, IVAL = 3, CLRI = 4, CALL = 5, FUNC = 6, DONE = 7,
            VARS = 8, LOAD = 9, SAVE = 10, JUMP = 11, TEST = 12, BVAL = 13, CHAR = 14, HOST = 15,

            IS_VOID = 16,
            V_EQU_0 = 17, V_LTH_0 = 18, V_LEQ_0 = 19, V_INC_0 = 20, V_DEC_0 = 21, V_INC_I = 22, V_DEC_I = 23, V_ADD_I = 24, V_SUB_I = 25, I_EQU_V = 26, I_LTH_V = 27, I_LEQ_V = 28, V_EQU_V = 29, V_LTH_V = 30, V_LEQ_V = 31,
            NOOP = INIT, ZERO = NOOP, FALSE = ZERO, IS_NULL = FALSE, TRUE = READ, IS_NOT_NULL = TRUE, REGZ = OVER, INT32 = IVAL, INT = INT32, LAST = INT, FPTR = CLRI, IN = CALL, OUT = FUNC, LIST = DONE,
            MADE = VARS, ARRAY = MADE, WHEN = LOAD, INTO = SAVE, LONG = HOST, INT64 = LONG, OPER = HOST, PUSH = OPER, DROP = OPER, ENUM = OPER, MAKE = OPER, EXIT = (1 << 24) - 1;
        private static readonly Interop[] I = [
            null, null, null, null,
            AS1, AI1, FS1, FI1,
            AS2, AI2, FS2, FI2
        ];
        internal int T, B, F;
        public readonly Version Version;
        private static void AS1(ref Delegate method, ref object s0, int t) { ref object a = ref Unsafe.Add(ref s0, t), st = ref a; ((Action<object, object>)method)(null, a); st = null; }
        private static void AI1(ref Delegate method, ref object s0, int t) { ref object a = ref Unsafe.Add(ref s0, t), st = ref a; ((Action<object, object>)method)(a, a = ref Unsafe.Add(ref a, 1)); st = null; }
        private static void FS1(ref Delegate method, ref object s0, int t) { ref object a = ref Unsafe.Add(ref s0, t), st = ref a; st = ((Func<object, object, object>)method)(null, a); }
        private static void FI1(ref Delegate method, ref object s0, int t) { ref object a = ref Unsafe.Add(ref s0, t), st = ref a; st = ((Func<object, object, object>)method)(a, a = ref Unsafe.Add(ref a, 1)); }
        private static void AS2(ref Delegate method, ref object s0, int t) { ref object a = ref Unsafe.Add(ref s0, t), st = ref a; ((Action<object, object, object>)method)(null, a, a = ref Unsafe.Add(ref a, 1)); st = null; }
        private static void AI2(ref Delegate method, ref object s0, int t) { ref object a = ref Unsafe.Add(ref s0, t), st = ref a; ((Action<object, object, object>)method)(a, a = ref Unsafe.Add(ref a, 1), a = ref Unsafe.Add(ref a, 1)); st = null; }
        private static void FS2(ref Delegate method, ref object s0, int t) { ref object a = ref Unsafe.Add(ref s0, t), st = ref a; st = ((Func<object, object, object, object>)method)(null, a, a = ref Unsafe.Add(ref a, 1)); }
        private static void FI2(ref Delegate method, ref object s0, int t) { ref object a = ref Unsafe.Add(ref s0, t), st = ref a; st = ((Func<object, object, object, object>)method)(a, a = ref Unsafe.Add(ref a, 1), a = ref Unsafe.Add(ref a, 1)); }
        private object Evaluate(Executive executive, int ip, int t = 0, int b = -1, int f = -1)
        {
            ref int c0 = ref MemoryMarshal.GetArrayDataReference(executive.C); ref long r0 = ref MemoryMarshal.GetArrayDataReference(executive.R), rt = ref r0;
            ref object s0 = ref MemoryMarshal.GetArrayDataReference(executive.S), st = ref s0, sb = ref s0, d0 = ref MemoryMarshal.GetArrayDataReference(executive.D);
            ref Delegate m0 = ref MemoryMarshal.GetArrayDataReference(executive.M), mt = ref m0;
            ref Interop i0 = ref MemoryMarshal.GetArrayDataReference(I), it = ref i0;
            int ce = executive.C.Length, x, p;
            bool n = false, z = n;
            object a, s;
            if (b < 0) { b = t; f = 1; }
            B = b; F = f; T = t;
            while (ip < ce)
            {
                switch (Unsafe.Add(ref c0, ip))
                {
                    case INIT: if ((st = ref Unsafe.Add(ref s0, T - 1)) is Array args && args.GetValue(0) is Module module) executive.Incept(module); else throw new InvalidOperationException(); ip++; break;
                    case READ: st = ref Unsafe.Add(ref s0, T++); st = sb = ref Unsafe.Add(ref d0, Unsafe.Add(ref c0, ++ip)); ip++; break;
                    case OVER: sb = ref Unsafe.Add(ref d0, Unsafe.Add(ref c0, ++ip)); sb = st = ref Unsafe.Add(ref s0, --T); ip++; break;
                    case IVAL: st = ref Unsafe.Add(ref s0, T++); st = Unsafe.Add(ref c0, ++ip); ip++; break;
                    case CLRI: p = Unsafe.Add(ref c0, ++ip); ip++; st = ref Unsafe.Add(ref s0, T++); st = NULL; x = p; p &= 65535; p >>= 2; it = ref Unsafe.Add(ref i0, x & 65535); it(ref Unsafe.Add(ref m0, x >> 16), ref s0, (T -= p) - 1); break;
                    case CALL: p = Unsafe.Add(ref c0, ++ip); x = Unsafe.Add(ref c0, ++ip); ip++; rt = ref Unsafe.Add(ref r0, F++); rt = ((long)B << 32) + (p << 24) + ip; ip = x; break;
                    case FUNC: p = Unsafe.Add(ref c0, ++ip); x = (int)(st = ref Unsafe.Add(ref s0, B + Unsafe.Add(ref c0, ++ip))); ip++; rt = ref Unsafe.Add(ref r0, F++); rt = ((long)B << 32) + (p << 24) + ip; ip = x; break;
                    case DONE: p = Unsafe.Add(ref c0, ++ip); st = ref Unsafe.Add(ref s0, --T); a = st; T -= p; rt = ref Unsafe.Add(ref r0, --F); B = (int)(rt >> 32); x = (int)(rt & EXIT); n = x == EXIT; T -= (int)((rt & int.MaxValue) >> 24); st = ref Unsafe.Add(ref s0, T - 1); st = a; ip = x; break;
                    case VARS: B = T++; T += Unsafe.Add(ref c0, ++ip); ip++; break;
                    case LOAD: st = ref Unsafe.Add(ref s0, T++); sb = ref Unsafe.Add(ref s0, B + Unsafe.Add(ref c0, ++ip)); st = sb; ip++; break;
                    case SAVE: st = ref Unsafe.Add(ref s0, --T); sb = ref Unsafe.Add(ref s0, B + Unsafe.Add(ref c0, ++ip)); sb = st; ip++; break;
                    case JUMP: x = Unsafe.Add(ref c0, ++ip); ip += x; break;
                    case TEST: x = Unsafe.Add(ref c0, ++ip); ip += z ? x : 1; break;
                    case BVAL: st = ref Unsafe.Add(ref s0, T++); st = NULL < (x = Unsafe.Add(ref c0, ++ip)) ? x == TRUE : null; ip++; break;
                    case CHAR: st = ref Unsafe.Add(ref s0, T++); st = (char)Unsafe.Add(ref c0, ++ip); ip++; break;
                    case HOST:
                        switch (Unsafe.Add(ref c0, ++ip))
                        {
                            case IS_NULL: /*OPER IS_NULL*/st = ref Unsafe.Add(ref s0, --T); z = st == null; ip++; break;
                            case IS_NOT_NULL: /*OPER IS_NOT_NULL*/st = ref Unsafe.Add(ref s0, --T); z = st != null; ip++; break;
                            case REGZ: /*PUSH REGZ*/st = ref Unsafe.Add(ref s0, T++); st = z; ip++; break;
                            case LAST: /*DROP LAST*/T--; ip++; break;
                            case FPTR: /*PUSH FPTR fn*/st = ref Unsafe.Add(ref s0, T++); st = Unsafe.Add(ref c0, ++ip); ip++; break;
                            case IN: /*ENUM IN*/st = ref Unsafe.Add(ref s0, T++); st = Executive.In; ip++; break;
                            case OUT: /*ENUM OUT*/st = ref Unsafe.Add(ref s0, T++); st = Executive.Out; ip++; break;
                            case LIST: /*ENUM LIST*/st = ref Unsafe.Add(ref s0, T - 1); st = ((IEnumerable<object>)st).ToList(); ip++; break;
                            case MADE: /*ENUM MADE or MAKE ARRAY*/a = st = ref Unsafe.Add(ref s0, T - 2); ip++; s = st = ref Unsafe.Add(ref s0, --T); st = ref Unsafe.Add(ref s0, T - 1); st = a is Type type && type.Equals(typeof(object)) ? Array.CreateInstance(type, (int)s) : new Executive.MadeEnumerable(executive, (IEnumerable<object>)s, a, Unsafe.Add(ref c0, ip)).Last(); ip++; break;
                            case WHEN: /*ENUM WHEN*/a = st = ref Unsafe.Add(ref s0, T - 2); ip++; s = st = ref Unsafe.Add(ref s0, --T); st = ref Unsafe.Add(ref s0, T - 1); st = new Executive.WhenEnumerable(executive, (IEnumerable<object>)s, a, Unsafe.Add(ref c0, ip++)); break;
                            case INTO: /*ENUM INTO*/a = st = ref Unsafe.Add(ref s0, T - 2); ip++; s = st = ref Unsafe.Add(ref s0, --T); st = ref Unsafe.Add(ref s0, T - 1); st = new Executive.IntoEnumerable(executive, (IEnumerable<object>)s, a, Unsafe.Add(ref c0, ip++)); break;
                            case LONG: /*MAKE LONG hi lo*/st = ref Unsafe.Add(ref s0, T++); st = Unsafe.Add(ref c0, ++ip) + ((long)Unsafe.Add(ref c0, ++ip) << 32); ip++; break;
                            default: st = ref Unsafe.Add(ref s0, T++); x = Unsafe.Add(ref c0, ip); p = Unsafe.Add(ref c0, ++ip); ip++; st = Executive.Value(x, p, ref Unsafe.Add(ref c0, ip)); ip++; break;
                        }
                        break;
                    case IS_VOID: z = ReferenceEquals(st = ref Unsafe.Add(ref s0, --T), Executive.Void); ip++; break;
                    case V_EQU_0: sb = ref Unsafe.Add(ref s0, B + Unsafe.Add(ref c0, ++ip)); st = ref Unsafe.Add(ref s0, --T); z = Equals(sb, st); ip++; break;
                    case V_LTH_0: sb = ref Unsafe.Add(ref s0, B + Unsafe.Add(ref c0, ++ip)); st = ref Unsafe.Add(ref s0, --T); z = sb is decimal ? (decimal)sb < Convert.ToDecimal(st) : sb is long ? (long)sb < Convert.ToInt64(st) : (int)sb < Convert.ToInt32(st); ip++; break;
                    case V_LEQ_0: sb = ref Unsafe.Add(ref s0, B + Unsafe.Add(ref c0, ++ip)); st = ref Unsafe.Add(ref s0, --T); z = sb is decimal ? (decimal)sb <= Convert.ToDecimal(st) : sb is long ? (long)sb <= Convert.ToInt64(st) : (int)sb <= Convert.ToInt32(st); ip++; break;
                    case V_INC_0: sb = ref Unsafe.Add(ref s0, B + Unsafe.Add(ref c0, ++ip)); st = ref Unsafe.Add(ref s0, --T); sb = sb is decimal ? (decimal)sb + Convert.ToDecimal(st) : sb is long ? (long)sb + Convert.ToInt64(st) : (object)((int)sb + Convert.ToInt32(st)); ip++; break;
                    case V_DEC_0: sb = ref Unsafe.Add(ref s0, B + Unsafe.Add(ref c0, ++ip)); st = ref Unsafe.Add(ref s0, --T); sb = sb is decimal ? (decimal)sb - Convert.ToDecimal(st) : sb is long ? (long)sb - Convert.ToInt64(st) : (object)((int)sb - Convert.ToInt32(st)); ip++; break;
                    case V_INC_I: sb = ref Unsafe.Add(ref s0, B + Unsafe.Add(ref c0, ++ip)); ip++; sb = sb is decimal ? (decimal)sb + Convert.ToDecimal(Unsafe.Add(ref c0, ip)) : sb is long ? (long)sb + Convert.ToInt64(Unsafe.Add(ref c0, ip)) : (object)((int)sb + Unsafe.Add(ref c0, ip)); ip++; break;
                    case V_DEC_I: sb = ref Unsafe.Add(ref s0, B + Unsafe.Add(ref c0, ++ip)); ip++; sb = sb is decimal ? (decimal)sb - Convert.ToDecimal(Unsafe.Add(ref c0, ip)) : sb is long ? (long)sb - Convert.ToInt64(Unsafe.Add(ref c0, ip)) : (object)((int)sb - Unsafe.Add(ref c0, ip)); ip++; break;
                    case V_ADD_I: sb = ref Unsafe.Add(ref s0, B + Unsafe.Add(ref c0, ++ip)); ip++; st = ref Unsafe.Add(ref s0, T++); st = sb is decimal ? (decimal)sb + Convert.ToDecimal(Unsafe.Add(ref c0, ip)) : sb is long ? (long)sb + Convert.ToInt64(Unsafe.Add(ref c0, ip)) : (object)((int)sb + Unsafe.Add(ref c0, ip)); ip++; break;
                    case V_SUB_I: sb = ref Unsafe.Add(ref s0, B + Unsafe.Add(ref c0, ++ip)); ip++; st = ref Unsafe.Add(ref s0, T++); st = sb is decimal ? (decimal)sb - Convert.ToDecimal(Unsafe.Add(ref c0, ip)) : sb is long ? (long)sb - Convert.ToInt64(Unsafe.Add(ref c0, ip)) : (object)((int)sb - Unsafe.Add(ref c0, ip)); ip++; break;
                    case I_EQU_V: x = Unsafe.Add(ref c0, ++ip); sb = ref Unsafe.Add(ref s0, B + Unsafe.Add(ref c0, ++ip)); z = x == Convert.ToInt32(sb); ip++; break;
                    case I_LTH_V: x = Unsafe.Add(ref c0, ++ip); sb = ref Unsafe.Add(ref s0, B + Unsafe.Add(ref c0, ++ip)); z = x < Convert.ToInt32(sb); ip++; break;
                    case I_LEQ_V: x = Unsafe.Add(ref c0, ++ip); sb = ref Unsafe.Add(ref s0, B + Unsafe.Add(ref c0, ++ip)); z = x <= Convert.ToInt32(sb); ip++; break;
                    case V_EQU_V: x = Unsafe.Add(ref c0, ++ip); sb = ref Unsafe.Add(ref s0, B + x); st = ref Unsafe.Add(ref s0, B + Unsafe.Add(ref c0, ++ip)); z = Equals(sb, st); ip++; break;
                    case V_LTH_V: x = Unsafe.Add(ref c0, ++ip); sb = ref Unsafe.Add(ref s0, B + x); st = ref Unsafe.Add(ref s0, B + Unsafe.Add(ref c0, ++ip)); z = sb is decimal ? (decimal)sb < Convert.ToDecimal(st) : sb is long ? (long)sb < Convert.ToInt64(st) : (int)sb < Convert.ToInt32(st); ip++; break;
                    case V_LEQ_V: x = Unsafe.Add(ref c0, ++ip); sb = ref Unsafe.Add(ref s0, B + x); st = ref Unsafe.Add(ref s0, B + Unsafe.Add(ref c0, ++ip)); z = sb is decimal ? (decimal)sb <= Convert.ToDecimal(st) : sb is long ? (long)sb <= Convert.ToInt64(st) : (int)sb <= Convert.ToInt32(st); ip++; break;
                    case '#': sb = ref Unsafe.Add(ref s0, B + Unsafe.Add(ref c0, ++ip)); st = ref Unsafe.Add(ref s0, T++); st = ((Array)sb).Length; ip++; break;
                    case '%': T -= 2; st = ref Unsafe.Add(ref s0, T); sb = ref Unsafe.Add(ref st, 1); st = st is decimal ? (decimal)st % Convert.ToDecimal(sb) : st is long ? (long)st % Convert.ToInt64(sb) : (object)((int)st % Convert.ToInt32(sb)); z = Convert.ToInt32(st) == 0; T++; ip++; break;
                    case '*': T -= 2; st = ref Unsafe.Add(ref s0, T); sb = ref Unsafe.Add(ref st, 1); st = st is decimal ? (decimal)st * Convert.ToDecimal(sb) : st is long ? (long)st * Convert.ToInt64(sb) : (object)((int)st * Convert.ToInt32(sb)); T++; ip++; break;
                    case '+': T -= 2; st = ref Unsafe.Add(ref s0, T); sb = ref Unsafe.Add(ref st, 1); st = st is decimal ? (decimal)st + Convert.ToDecimal(sb) : st is long ? (long)st + Convert.ToInt64(sb) : (object)((int)st + Convert.ToInt32(sb)); T++; ip++; break;
                    case '-': T -= 2; st = ref Unsafe.Add(ref s0, T); sb = ref Unsafe.Add(ref st, 1); st = st is decimal ? (decimal)st - Convert.ToDecimal(sb) : st is long ? (long)st - Convert.ToInt64(sb) : (object)((int)st - Convert.ToInt32(sb)); T++; ip++; break;
                    case '/': T -= 2; st = ref Unsafe.Add(ref s0, T); sb = ref Unsafe.Add(ref st, 1); st = st is decimal ? (decimal)st / Convert.ToDecimal(sb) : st is long ? (long)st / Convert.ToInt64(sb) : (object)((int)st / Convert.ToInt32(sb)); T++; ip++; break;
                    case '@': sb = ref Unsafe.Add(ref s0, B + Unsafe.Add(ref c0, ++ip)); st = ref Unsafe.Add(ref s0, T - 1); x = (int)st; st = ((Array)sb).GetValue(x); ip++; break;
                    case ':': sb = ref Unsafe.Add(ref s0, B + Unsafe.Add(ref c0, ++ip)); st = ref Unsafe.Add(ref s0, T - 2); a = st; st = ref Unsafe.Add(ref s0, T - 1); x = (int)st; ((Array)sb).SetValue(a, x); st = ref Unsafe.Add(ref s0, --T - 1); st = sb; ip++; break;
                    default: throw new InvalidOperationException($"Invalid op code ({Unsafe.Add(ref c0, ip)})");
                }
            }
            return T-- == 1 ? s0 : n ? executive.S[T] : throw new InvalidOperationException($"Invalid stack ({T})");
        }
        public VM(int versionNumber = 0) => Version = new Version(versionNumber);
        public Module Make((int[], object[]) relocatable, int k = 0) => Executive.Create(this, relocatable, k);
        public object Call(Executive executive, int ip, params object[] args) { var t = 0; Array.Copy(args ??= [], 0, executive.S, 0, args.Length); t += args.Length; executive.R[0] = (args.Length << 24) + EXIT; return Evaluate(executive, ip, t); }
        public object Back(Executive executive, int ip, params object[] args) { Array.Copy(args ??= [], 0, executive.S, T, args.Length); T += args.Length + 1; executive.R[F++] = ((long)B << 32) + (args.Length << 24) + EXIT; return Evaluate(executive, ip, T, B, F); }
    }
    internal class Program
    {
        const int ITER = 10_000_000, N = 12;
        static void Main(string[] args)
        {
            var vm = new VM(0x1_00_01);

            int[] c = [
                VM.JUMP, 7, vm.Version.Number, -1,
                178, 0, -vm.Version.Number, 4096,

                VM.INIT,

                VM.VARS, 0,
                VM.INT, 0,
                '@', -1,
                
                VM.DONE, 0,

                0,

                VM.VARS, 1,

                VM.PUSH, VM.FPTR, -9, // Get Fact's address
                VM.SAVE, 1, // Store it in local 1
                VM.LOAD, -1,
                VM.FUNC, 1, 1, // Invoke Fact by local 1

                VM.DONE, 1,

                VM.VARS, 0, // Fact(n) offset: 32
                VM.I_LTH_V, 1, -1,
                VM.TEST, 5,
                VM.INT, 1,
                VM.JUMP, 10,
                VM.LOAD, -1,
                VM.V_SUB_I, -1, 1,
                VM.CALL, 1, -9,
                '*',
                VM.DONE, 0,

                VM.VARS, 0, // Fib(n) offset: 54
                VM.I_LTH_V, 1, -1,
                VM.TEST, 5,
                VM.LOAD, -1,
                VM.JUMP, 14,
                VM.V_SUB_I, -1, 2,
                VM.CALL, 1, -10,
                VM.V_SUB_I, -1, 1,
                VM.CALL, 1, -10,
                '+',
                VM.DONE, 0,

                VM.VARS, 3, // Sum(r) offset: 80
                VM.INT, 0,
                VM.SAVE, 1,
                VM.INT, 0,
                VM.SAVE, 2,
                '#', -1,
                VM.SAVE, 3,
                VM.V_LTH_V, 2, 3,
                VM.TEST, 5,
                VM.LOAD, 1,
                VM.DONE, 3,
                VM.LOAD, 2,
                '@', -1,
                VM.V_INC_0, 1,
                VM.V_INC_I, 2, 1,
                VM.JUMP, -19,

                VM.VARS, 0, // let IsEven(_, vm, at): void vm ? _ : (vm % 2) == 0
                VM.LOAD, -2,
                VM.IS_VOID,
                VM.TEST, 12,
                VM.LOAD, -2,
                VM.INT, 2,
                '%',
                VM.DROP, VM.LAST,
                VM.PUSH, VM.REGZ,
                VM.JUMP, 3,
                VM.LOAD, -3,
                VM.DONE, 0,

                0, 0,

                VM.VARS, 0, // let WhenEven(r): $ r ? IsEven
                VM.BVAL, VM.NULL,
                VM.LOAD, -1,
                VM.ENUM, VM.WHEN, -12,
                VM.DONE, 0,

                0,

                VM.VARS, 0, // let Sum2(_, sum, vm): void sum ? 0 : sum + vm
                VM.LOAD, -3,
                VM.IS_VOID,
                VM.TEST, 8,
                VM.LOAD, -3,
                VM.LOAD, -2,
                '+',
                VM.JUMP, 3,
                VM.INT, 0,
                VM.DONE, 0,

                0, 0,

                VM.VARS, 0, // let ArraySum(r): ... r @ Sum
                VM.BVAL, VM.NULL,
                VM.LOAD, -1,
                VM.ENUM, VM.MADE, -14,
                VM.DONE, 0,

                0,

                16, 8, 0, 1, 2, 3, /*typeof(int)*/4, /*AList=ArrayList*/5, /*AList::Repeat*/6, /*arrayListRepeat*/7, /*NotMain*/18, /*Fact*/32, /*Fib*/54, /*Sum*/80, /*IsEven*/114, /*WhenEven*/138, /*Sum2*/150, /*ArraySum*/170
            ];

            object[] d = [Guid.NewGuid(), "TestMe", null, null, null, null, null, null, "@#", "@$", "@%", "@&", "@int=.b7/Int32", "@AList=System.Collections.ArrayList", "@AList::Repeat#2:System.Int32,System.Int32", "@arrayListRepeat=AList::Repeat", "&NotMain", "&Fact", "&Fib", "&Sum", "&IsEven", "&WhenEven", "&Sum2", "&ArraySum"];

            var kernel = Executive.Create(vm, Executive.Kernel(".b7"));
            var vmExec = kernel.Executive;
            var testMe = vmExec.Load((c, d));

            int[] c2 = [
                VM.JUMP, 7, vm.Version.Number, -1,
                24, 0, -vm.Version.Number, 0,

                VM.VARS, 0,
                VM.INT, 1970,
                VM.INT, 17,
                VM.CLRI, -5,
                VM.OVER, -4,
                VM.INT, 0,
                '@', -1,
                VM.DONE, 0,

                0, 0, 0, 0,

                8, 6, 0, 1, 2, 3, /*initResult*/4, /*repeat*/5, /*NotMain*/8, /*TestMeMain*/0
            ];

            object[] d2 = [
                Guid.NewGuid(), "Test2", null, null, null, null, "@#", "@$", "@%", "@&", "@initResult", "@repeat=TestMe/arrayListRepeat", "&NotMain", "&TestMeMain=TestMe/NotMain"
            ];

            var test2 = vmExec.Load((c2, d2));
            var test2Main = test2.AddressOf("NotMain");
            var test2TestMeMain = test2.AddressOf("TestMeMain");
            var test2Repeat = test2.AddressOf("repeat");
            var test2Result = test2.AddressOf("initResult");
            var test2ExecTest2Main = vmExec.Call(test2Main.At, [new object[] { test2 }]) == test2;
            var test2ExecTestMeMain = (long)vmExec.Call(test2TestMeMain.At, 6L);
            var test2OK =
                vmExec.Loaded.Count == 4 &&
                testMe.Name == "TestMe" &&
                testMe.IsReady &&
                test2.IsReady &&
                testMe.RequiredVM == vm.Version.Number &&
                testMe.Version.Number == vm.Version.Number &&
                testMe.HasInit &&
                !test2.HasInit &&
                test2ExecTestMeMain == 720L &&
                test2ExecTest2Main &&
                test2Result != null &&
                vmExec.D[test2Result.At] is ArrayList al &&
                al.Count == 17 &&
                al[0] is int year &&
                year == 1970;

            Console.WriteLine($"test2OK: {test2OK} - TestMe: {testMe.Version}");
            Console.WriteLine();

            var addr0 = testMe.AddressOf("#", true);

            var addr0bis = testMe.AddressOf($"#{testMe.Id:N}::#");

            var addr1 = testMe.AddressOf(".b7::$", true);

            var addr2 = testMe.AddressOf("TestMe::$", true);

            var addr3 = testMe.AddressOf("::Fact");

            var addr3bis = testMe.AddressOf($"#{testMe.Id:N}::Fact");

            var addr4 = testMe.AddressOf("Fib");

            var addr5 = testMe.AddressOf(".b7::String", true);

            var addr6 = testMe.AddressOf(".b7::Int32", true);

            var addr7 = testMe.AddressOf("TestMe::int", true);

            var alsoTestMe =
                vmExec.Loaded.FirstOrDefault(m => m.Name == "TestMe");

            var _40k = Enumerable.Range(0, 40_000).Cast<object>().ToArray();

            var _TestMeMain = alsoTestMe.AddressOf("NotMain");

            var _Fact = alsoTestMe.AddressOf("Fact");

            var _Fib = alsoTestMe.AddressOf("Fib");

            var _Sum = alsoTestMe.AddressOf("Sum");

            var _IsEven = alsoTestMe.AddressOf("IsEven");

            var _WhenEven = alsoTestMe.AddressOf("WhenEven");

            var _ArraySum = alsoTestMe.AddressOf("ArraySum");

            var f12 = vmExec.Call(_TestMeMain.At, N);

            var isNineEven = vmExec.Call(_IsEven.At, null, 9, null);
            var isTenEven = vmExec.Call(_IsEven.At, null, 10, null);

            object[] digits = [0, 1, 2, 3, 4, 5, 6, 7, 8, 9];

            var digitsParity = (IEnumerable<object>)vmExec.Call(_WhenEven.At, [digits]);

            Console.WriteLine("Even digits:");
            foreach (var even in digitsParity)
            {
                Console.Write($" {even}");
            }

            vmExec.Forget();

            var sum_1_3_7 = (int)vmExec.Call(_ArraySum.At, [new object[] { 1, 3, 7 }]);

            vmExec.Forget();

            Console.WriteLine();

            GC.Collect();
            Console.WriteLine($"B7 VM (aka \"Biotin\")... About to sum 0...40k x 1,000 times...");
            Console.WriteLine("Press a key...");
            Console.ReadKey(true);

            var sum = 0L;
            var sw = Stopwatch.StartNew();
            for (var i = 0; i < 1_000; i++)
            {
                sum += (int)vmExec.Call(_Sum.At, [_40k]);
            }
            sw.Stop();
            Console.WriteLine();
            Console.WriteLine($"Sum(40k) x 1000 times = {sum} ... in {sw.ElapsedMilliseconds} ms");
            Console.WriteLine();

            vmExec.Forget();

            GC.Collect();
            Console.WriteLine($"B7 VM (aka \"Biotin\")... About to compute 12! x {ITER:0,0} times...");
            Console.WriteLine("Press a key...");
            Console.ReadKey(true);

            sw = Stopwatch.StartNew();
            long r = 0;
            for (var i = 0; i < ITER; i++)
            {
                r += (int)vmExec.Call(_Fact.At, N);
            }
            sw.Stop();

            Console.WriteLine();
            Console.WriteLine($"12! = {f12} x {ITER:0,0} times = {r:0,0} ... in {sw.ElapsedMilliseconds} ms");
            Console.WriteLine();

            vmExec.Forget();

            GC.Collect();
            Console.WriteLine($"B7 VM (aka \"Biotin\")... About to compute Fib(40) (only once)...");
            Console.WriteLine("Press a key...");
            Console.ReadKey(true);

            sw = Stopwatch.StartNew();
            r = (int)vmExec.Call(_Fib.At, 40);
            sw.Stop();

            Console.WriteLine();
            Console.WriteLine($"Fib(40) = {r} ... in {sw.ElapsedMilliseconds} ms");
            Console.WriteLine();

            vmExec.Forget();

            int[] random2Code = [
                VM.JUMP, 7, vm.Version.Number, -1,
                54, 0, -vm.Version.Number, 0,

                VM.VARS, 0,
                VM.INT, 0,
                '@', -1,
                VM.DONE, 0,

                0, 0,

                VM.VARS, 0, // let Modulo17(_, vm, at): void vm ? _ : (intParse(vm) % 17) == 0
                VM.LOAD, -3,
                VM.IS_VOID,
                VM.TEST, 14,
                VM.LOAD, -3,
                VM.CLRI, -6,
                VM.INT, 17,
                '%',
                VM.DROP, VM.LAST,
                VM.PUSH, VM.REGZ,
                VM.JUMP, 3,
                VM.LOAD, -4,
                VM.DONE, 0,

                0, 0,

                VM.VARS, 0, // Random2StressTest
                VM.BVAL, VM.NULL,
                VM.LOAD, -1,
                VM.ENUM, VM.WHEN, -7,
                VM.ENUM, VM.LIST, // ToList()
                VM.DONE, 0,

                0,

                9, 7, 0, 1, 2, 3, 4, 5, 6, /*Modulo17*/18, /*Random2StressTest*/44
            ];

            object[] random2Data = [
                Guid.NewGuid(), "Random2Stress", null, null, // (Standard prologue)
                null, null, null, // (Interop imports placeholder)

                // (Symbol table)
                "@#", "@$", "@%", "@&", // (Standard prologue)
                "@int=System.Int32", "@int::Parse#1:System.String", /*(For convenience)*/"@parseInt=int::Parse",

                "&Modulo17", /*(The stress test function proper)*/"&Random2StressTest"
            ];

            var random = new Random(DateTime.UtcNow.Millisecond);
            var random_integer_strings = Enumerable.Range(0, 10 * 1000 * 1000).Select(_ => random.Next(int.MaxValue).ToString()).Cast<object>().ToArray();

            var random2 = vmExec.Load((random2Code, random2Data));
            var random2StressTest = random2.AddressOf("Random2StressTest");

            Console.WriteLine($"B7 VM (aka \"Biotin\")... About to parse and filter (modulo 17) {random_integer_strings.Length:0,0} random integers...");
            Console.WriteLine($"First: {random_integer_strings[0]}");
            Console.WriteLine($"Last : {random_integer_strings[random_integer_strings.Length - 1]}");

            GC.Collect();
            Console.WriteLine("Press a key...");
            Console.ReadKey(true);

            sw = Stopwatch.StartNew();
            var random2Result = (List<object>)vmExec.Call(random2StressTest.At, [random_integer_strings]);
            sw.Stop();

            Console.WriteLine();
            Console.WriteLine($"Filtered... in {sw.ElapsedMilliseconds} ms (first: {random2Result[0]}/17={int.Parse((string)random2Result[0])/17}, last: {random2Result[random2Result.Count - 1]}/17={int.Parse((string)random2Result[random2Result.Count - 1])/17} ... out of {random2Result.Count})");
            Console.WriteLine();

            Console.WriteLine("Press a key...");
            Console.ReadKey(true);
        }
        public static int Fact(int n) => 1 < n ? n * Fact(n - 1) : 1;
        public static int Fib(int n) => 1 < n ? Fib(n - 1) + Fib(n - 2) : n;
        public static int Sum(object[] a)
        {
            var sum = 0;
            foreach (var v in a)
            {
                sum += (int)v;
            }
            return sum;
        }
    }
}