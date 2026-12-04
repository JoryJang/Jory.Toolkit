using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;

namespace Jory.IOC
{
    /// <summary>
    /// IOC 容器核心实现（线程安全）。
    /// 负责：维护注册表、解析服务、并自动完成“构造函数 / 属性 / 方法”三级依赖注入。
    /// 实现 IContainer（= IResolver + IRegistrator），并额外实现 IDisposable 以释放其创建的可释放实例。
    /// </summary>
    /// <remarks>
    /// 目标框架：.NET Framework 4.5。代码使用了 out _、is 模式匹配、只读自动属性等 C# 6/7 语法，
    /// 需 VS2017 及以上（Roslyn）编译器；这些语法不依赖新运行时，在 .NET 4.5 上可正常运行。
    /// </remarks>
    public sealed class Container : IContainer, IDisposable
    {
        #region 字段

        /// <summary>
        /// 注册表：键 = “服务类型全名 + Key”，值 = 依赖描述符。
        /// 使用线程安全的 ConcurrentDictionary 存储。
        /// </summary>
        private readonly ConcurrentDictionary<string, DependencyDescriptor> m_registrations
            = new ConcurrentDictionary<string, DependencyDescriptor>();

        /// <summary>
        /// 反射信息缓存：避免每次解析都重复做昂贵的反射（选择构造函数、收集属性/方法）。
        /// 键为“实现类型”，值为该类型的注入信息。多个线程首次访问同一类型时由 GetOrAdd 保证只计算一次。
        /// </summary>
        private readonly ConcurrentDictionary<Type, InjectionInfo> m_injectionCache
            = new ConcurrentDictionary<Type, InjectionInfo>();

        /// <summary>
        /// 容器自身创建、且实现了 IDisposable 的实例集合，便于在容器释放时统一回收。
        /// 键 = 实例，值 = 登记序号（Dispose 时按序号倒序释放，后创建的先释放，尽量让依赖方先于被依赖方回收）。
        /// 注意：用户通过 RegisterSingleton(instance) 显式传入的实例不在此列（由用户自行管理）。
        /// </summary>
        private readonly ConcurrentDictionary<IDisposable, long> m_disposables
            = new ConcurrentDictionary<IDisposable, long>();

        /// <summary>释放跟踪登记序号计数器（Interlocked 递增）。</summary>
        private long m_trackSequence;

        /// <summary>
        /// 每个线程独立的“正在解析的类型栈”，用于检测循环依赖，避免无限递归。
        /// 使用 ThreadLocal 保证线程隔离，且每个 Container 实例拥有独立的 ThreadLocal（互不干扰）。
        /// </summary>
        private readonly ThreadLocal<Stack<Type>> m_resolveStack
            = new ThreadLocal<Stack<Type>>(() => new Stack<Type>());

        /// <summary>
        /// 是否跟踪瞬态实例（含 ResolveWithoutRoot 创建的实例）并在 Dispose 时统一释放。
        /// 默认 false：符合主流 DI 容器（Autofac/Unity/MS DI）的约定——瞬态由调用方自行管理，
        /// 避免长期运行的服务因瞬态无限累积而内存泄漏。
        /// 如需旧行为（容器自动跟踪并释放瞬态），请使用 new Container(true)。
        /// 单例实例始终由容器跟踪，不受此开关影响。
        /// </summary>
        private readonly bool m_trackTransients;

        /// <summary>释放标志：0 = 未释放，1 = 已释放。用 Interlocked 保证线程安全。</summary>
        private int m_disposed;

        #endregion

        #region 构造

        /// <summary>
        /// 创建容器（默认不跟踪瞬态），并把容器自身注册为 IResolver / IServiceProvider（单例），
        /// 从而允许把容器本身作为依赖注入（例如某服务需要 IResolver 来动态解析其它服务）。
        /// </summary>
        public Container() : this(false)
        {
        }

        /// <summary>
        /// 创建容器，并指定是否跟踪瞬态实例。
        /// </summary>
        /// <param name="trackTransients">
        /// true：瞬态与 ResolveWithoutRoot 创建的可释放实例也由容器跟踪并在 Dispose 时释放（旧行为，注意可能的内存累积）；
        /// false（默认）：仅跟踪单例，瞬态由调用方自行释放（推荐，可配合 Release(instance) 显式回收）。
        /// </param>
        public Container(bool trackTransients)
        {
            m_trackTransients = trackTransients;
            this.RegisterSingleton<IResolver>(this);
            this.RegisterSingleton<IServiceProvider>(this);
        }

        #endregion

        #region IContainer / IRegistrator 实现

        /// <inheritdoc/>
        public IResolver BuildResolver()
        {
            ThrowIfDisposed();
            return this;
        }

        /// <inheritdoc/>
        /// <summary>
        /// 返回所有已注册描述符的快照（ToArray 复制），避免外部枚举期间注册表变更引发异常。
        /// </summary>
        public IEnumerable<DependencyDescriptor> GetDescriptors()
        {
            return m_registrations.Values.ToArray();
        }

        /// <inheritdoc/>
        /// <summary>兼容 IServiceProvider：直接转发到 Resolve。</summary>
        public object GetService(Type serviceType)
        {
            ThrowIfDisposed();
            // 兼容 IServiceProvider 约定：未注册的类型返回 null（而非抛异常）；
            // 已注册但构造失败（如循环依赖）仍会冒泡异常，便于排查。
            if (serviceType == null)
            {
                return null;
            }

            if (IsRegistered(serviceType))
            {
                return Resolve(serviceType);
            }

            return null;
        }

        /// <inheritdoc/>
        public bool IsRegistered(Type fromType)
        {
            return IsRegistered(fromType, null);
        }

        /// <inheritdoc/>
        public bool IsRegistered(Type fromType, string key)
        {
            if (fromType == null)
            {
                throw new ArgumentNullException("fromType");
            }

            // 与 ResolveInternal 保持一致的两段查找：先查开放泛型定义键，再查原始类型键，
            // 这样“注册开放泛型定义”与“注册具体闭合泛型”都能被查到。
            if (fromType.IsGenericType)
            {
                Type openType = fromType.GetGenericTypeDefinition();
                if (m_registrations.ContainsKey(BuildKey(openType, key)))
                {
                    return true;
                }
            }

            return m_registrations.ContainsKey(BuildKey(fromType, key));
        }

        /// <summary>
        /// 生成注册表键。null/空 Key 视为默认键；命名 Key 用 NUL 字符分隔，
        /// 避免“类型名 + Key”直接拼接时与其它类型名碰撞（如 IFoo + "Bar" 与 IFooBar）。
        /// </summary>
        private static string BuildKey(Type type, string key)
        {
            return string.IsNullOrEmpty(key) ? type.FullName : type.FullName + (char)0 + key;
        }

        /// <inheritdoc/>
        public void Register(DependencyDescriptor descriptor)
        {
            Register(descriptor, null);
        }

        /// <inheritdoc/>
        public void Register(DependencyDescriptor descriptor, string key)
        {
            ThrowIfDisposed();
            if (descriptor == null)
            {
                throw new ArgumentNullException("descriptor");
            }
            if (descriptor.FromType == null)
            {
                throw new ArgumentException("descriptor.FromType 不能为 null。", "descriptor");
            }

            string k = BuildKey(descriptor.FromType, key);

            // 重复注册后者覆盖。不用 AddOrUpdate：其更新委托在竞争时可能被多次调用，
            // 不适合承载 UntrackDisposable 这类副作用。改用 TryAdd/TryUpdate 循环，
            // 确保副作用只在替换真正成功后执行一次。
            while (true)
            {
                DependencyDescriptor existing;
                if (m_registrations.TryGetValue(k, out existing))
                {
                    if (m_registrations.TryUpdate(k, descriptor, existing))
                    {
                        if (!ReferenceEquals(existing, descriptor))
                        {
                            // 覆盖前清理旧描述符持有的单例实例登记，避免旧实例残留在 m_disposables 中。
                            UntrackDisposable(existing);
                        }
                        return;
                    }
                }
                else if (m_registrations.TryAdd(k, descriptor))
                {
                    return;
                }
            }
        }

        /// <inheritdoc/>
        public void Unregister(DependencyDescriptor descriptor)
        {
            Unregister(descriptor, null);
        }

        /// <inheritdoc/>
        public void Unregister(DependencyDescriptor descriptor, string key)
        {
            ThrowIfDisposed();
            if (descriptor == null)
            {
                throw new ArgumentNullException("descriptor");
            }

            string k = BuildKey(descriptor.FromType, key);
            DependencyDescriptor old;
            if (m_registrations.TryRemove(k, out old))
            {
                // 移除注册时，把旧单例实例从待释放集合中摘除（由调用方决定是否自行 Dispose）。
                UntrackDisposable(old);
            }
        }

        #endregion

        #region IResolver 实现（公共解析入口）

        /// <inheritdoc/>
        public object Resolve(Type fromType)
        {
            return ResolveCore(fromType, null);
        }

        /// <inheritdoc/>
        public object Resolve(Type fromType, string key)
        {
            return ResolveCore(fromType, key);
        }

        /// <summary>
        /// 解析（创建）一个“未注册的根类型”实例，并按构造函数 / 属性 / 方法三级注入其成员依赖。
        /// 适用于“目标类型本身不注册到容器，但其成员依赖已注册”的场景。
        /// <para>
        /// 与扩展方法 <see cref="ContainerExtension.ResolveWithoutRoot(IResolver, Type)"/> 相比，本实例方法
        /// 复用容器内部的反射缓存、循环依赖检测，并完整支持属性与方法注入（扩展方法在非 Container 时走 fallback）。
        /// </para>
        /// </summary>
        /// <param name="fromType">要创建的根类型（无需注册）。</param>
        /// <returns>创建并注入完成后的实例。</returns>
        public object ResolveWithoutRoot(Type fromType)
        {
            ThrowIfDisposed();
            if (fromType == null)
            {
                throw new ArgumentNullException("fromType");
            }

            Stack<Type> stack = m_resolveStack.Value;
            if (stack.Contains(fromType))
            {
                string chain = string.Join(" -> ", stack.Reverse().Select(t => t.FullName))
                                + " -> " + fromType.FullName;
                throw new InvalidOperationException("检测到循环依赖：" + chain);
            }

            stack.Push(fromType);
            try
            {
                InjectionInfo info = m_injectionCache.GetOrAdd(fromType, ComputeInjectionInfo);
                object instance = InstantiateAndInject(info, fromType);
                // 行为与瞬态一致：是否由容器跟踪受 m_trackTransients 控制。
                TrackIfDisposable(instance, m_trackTransients);
                return instance;
            }
            finally
            {
                stack.Pop();
            }
        }

        /// <summary>
        /// 显式释放一个由容器创建（且被跟踪）的实例：从待释放集合移除并调用其 Dispose。
        /// 用于在使用完瞬态实例后主动回收，避免长时间持有造成内存压力。
        /// 若实例未被容器跟踪（如 trackTransients=false 创建的瞬态，或用户显式注册的单例实例），本方法不做任何事。
        /// </summary>
        /// <param name="instance">要释放的实例。</param>
        public void Release(object instance)
        {
            if (instance == null)
            {
                return;
            }

            IDisposable d = instance as IDisposable;
            if (d == null)
            {
                return;
            }

            if (m_disposables.TryRemove(d, out _))
            {
                try
                {
                    d.Dispose();
                }
                catch
                {
                    // 忽略单个释放异常，避免影响调用方。
                }
            }
        }

        #endregion

        #region 解析核心

        /// <summary>
        /// 解析核心逻辑：统一处理“带 Key / 不带 Key”、“泛型 / 非泛型”的查找与创建，
        /// 并在入口处做循环依赖检测（借助线程独立的解析栈）。
        /// </summary>
        /// <param name="fromType">请求的服务抽象类型。</param>
        /// <param name="key">命名 Key（可为 null）。</param>
        /// <returns>解析得到的实例。</returns>
        private object ResolveCore(Type fromType, string key)
        {
            ThrowIfDisposed();
            if (fromType == null)
            {
                throw new ArgumentNullException("fromType");
            }

            Stack<Type> stack = m_resolveStack.Value;

            // 循环依赖检测：当前类型已在本次解析链中，说明出现环。
            if (stack.Contains(fromType))
            {
                string chain = string.Join(" -> ", stack.Reverse().Select(t => t.FullName))
                                + " -> " + fromType.FullName;
                throw new InvalidOperationException("检测到循环依赖：" + chain);
            }

            stack.Push(fromType);
            try
            {
                return ResolveInternal(fromType, key);
            }
            finally
            {
                // 无论成功还是抛异常，都要出栈，否则会影响同线程后续解析。
                stack.Pop();
            }
        }

        /// <summary>
        /// 真正的查找 + 创建（不含循环检测，循环检测在 ResolveCore 中统一处理）。
        /// </summary>
        private object ResolveInternal(Type fromType, string key)
        {
            DependencyDescriptor descriptor;

            // —— 泛型分支：把闭合泛型转为开放泛型定义去注册表匹配 ——
            if (fromType.IsGenericType)
            {
                Type openType = fromType.GetGenericTypeDefinition();
                if (m_registrations.TryGetValue(BuildKey(openType, key), out descriptor))
                {
                    return CreateOrGet(descriptor, fromType, key);
                }
            }

            // —— 非泛型 / 泛型未命中分支 ——
            if (m_registrations.TryGetValue(BuildKey(fromType, key), out descriptor))
            {
                return CreateOrGet(descriptor, fromType, key);
            }

            // —— 未注册处理 ——
            // 简单类型（基础类型/字符串/枚举/常用值类型）：返回 null（与 TryResolve 语义一致，便于“可选依赖”场景）。
            if (IsSimpleType(fromType))
            {
                return null;
            }

            // 其它类型未注册：抛出带类型名的明确异常，便于排查（原实现仅抛无信息 Exception）。
            throw new InvalidOperationException(string.Format(
                "类型 {0} 尚未注册，无法解析。请先调用 Register / RegisterSingleton / RegisterTransient 注册，" +
                "或使用 ResolveWithoutRoot 解析未注册的根类型。", fromType.FullName));
        }

        /// <summary>
        /// 根据描述符的生命周期返回实例：
        /// 单例按“请求类型”缓存（开放泛型注册下每个闭合类型各一个单例），双重检查锁保证唯一；
        /// 瞬态每次新建；若设置了工厂委托则优先调用工厂（单例下工厂结果会被缓存）。
        /// 注意：工厂在锁内执行，工厂委托中应避免交叉解析其它可能形成环的单例（跨线程死锁风险）。
        /// </summary>
        private object CreateOrGet(DependencyDescriptor descriptor, Type requestedType, string key)
        {
            // —— 单例 ——
            if (descriptor.Lifetime == Lifetime.Singleton)
            {
                // 用户显式注册的实例直接返回（不参与容器创建与释放跟踪）。
                if (descriptor.ToInstance != null)
                {
                    return descriptor.ToInstance;
                }

                // 缓存键为请求类型：开放泛型注册（IRepo<> -> Repo<>）时，
                // IRepo<int> 与 IRepo<string> 各自缓存一个单例，互不串用。
                // ConcurrentDictionary 读取自带内存屏障，锁外读取安全。
                object cached;
                if (descriptor.TryGetCachedInstance(requestedType, out cached))
                {
                    return cached;
                }

                lock (descriptor.SyncRoot)
                {
                    if (descriptor.TryGetCachedInstance(requestedType, out cached))
                    {
                        return cached;
                    }

                    object instance;
                    if (descriptor.ImplementationFactory != null)
                    {
                        instance = descriptor.ImplementationFactory.Invoke(this);
                        if (descriptor.OnResolved != null)
                        {
                            descriptor.OnResolved.Invoke(instance);
                        }
                        TrackIfDisposable(instance, true);
                    }
                    else
                    {
                        Type toType = descriptor.ToType;
                        // 开放泛型注册：用请求的具体类型参数还原实现类型。
                        if (toType.IsGenericTypeDefinition)
                        {
                            toType = toType.MakeGenericType(requestedType.GetGenericArguments());
                        }

                        instance = Create(descriptor, toType);
                    }

                    descriptor.CacheInstance(requestedType, instance);
                    return instance;
                }
            }

            // —— 瞬态：工厂优先，否则每次新建 ——
            if (descriptor.ImplementationFactory != null)
            {
                object instance = descriptor.ImplementationFactory.Invoke(this);
                if (descriptor.OnResolved != null)
                {
                    descriptor.OnResolved.Invoke(instance);
                }
                TrackIfDisposable(instance, m_trackTransients);
                return instance;
            }

            Type transientToType = descriptor.ToType;
            if (transientToType.IsGenericTypeDefinition)
            {
                transientToType = transientToType.MakeGenericType(requestedType.GetGenericArguments());
            }

            return Create(descriptor, transientToType);
        }

        #endregion

        #region 实例创建与依赖注入

        /// <summary>
        /// 创建实现类型实例，并完成“构造 / 属性 / 方法”三级依赖注入；随后触发 OnResolved 回调并登记可释放实例。
        /// 注入信息（构造函数选择、需注入的属性与方法）优先从缓存读取，避免重复反射。
        /// </summary>
        /// <param name="descriptor">本条注册的描述符（用于触发 OnResolved 回调，可为 null 表示无回调）。</param>
        /// <param name="toType">实际要实例化的类型（可能已套用泛型参数）。</param>
        /// <returns>创建好的实例。</returns>
        private object Create(DependencyDescriptor descriptor, Type toType)
        {
            InjectionInfo info = m_injectionCache.GetOrAdd(toType, ComputeInjectionInfo);
            object instance = InstantiateAndInject(info, toType);

            // 解析完成回调（单例仅触发一次；瞬态每次触发）。
            if (descriptor != null && descriptor.OnResolved != null)
            {
                descriptor.OnResolved.Invoke(instance);
            }

            // 单例始终跟踪；瞬态根据 m_trackTransients 决定。
            bool track = descriptor == null
                ? m_trackTransients
                : (descriptor.Lifetime == Lifetime.Singleton || m_trackTransients);
            TrackIfDisposable(instance, track);

            return instance;
        }

        /// <summary>
        /// 按注入信息实例化类型并完成“构造 / 属性 / 方法”三级注入。
        /// 该方法被 Create（已注册类型）与 ResolveWithoutRoot（未注册根类型）共用，保证注入逻辑一致且共享反射缓存。
        /// 注入范围（Do* 标志）、特性与参数信息均已缓存在 InjectionInfo 中，此处不再做反射查询。
        /// </summary>
        /// <param name="info">类型的注入信息（来自缓存）。</param>
        /// <param name="toType">要实例化的类型。</param>
        /// <returns>实例化并注入完成后的实例。</returns>
        private object InstantiateAndInject(InjectionInfo info, Type toType)
        {
            // —— 1) 构造函数注入 ——
            object[] ctorArgs = null;
            if (info.DoConstructor && info.CtorParameters.Length > 0)
            {
                ctorArgs = new object[info.CtorParameters.Length];
                for (int i = 0; i < info.CtorParameters.Length; i++)
                {
                    ctorArgs[i] = ResolveParameter(info.CtorParameters[i]);
                }
            }

            object instance = (ctorArgs == null || ctorArgs.Length == 0)
                ? Activator.CreateInstance(toType)
                : Activator.CreateInstance(toType, ctorArgs);

            // —— 2) 属性注入（未启用时数组为空）——
            foreach (PropertyInjection prop in info.InjectProperties)
            {
                object value = ResolveMember(prop.Property.PropertyType, prop.Attribute);
                prop.Property.SetValue(instance, value);
            }

            // —— 3) 方法注入（未启用时数组为空）——
            foreach (MethodInjection method in info.InjectMethods)
            {
                object[] args = new object[method.Parameters.Length];
                for (int i = 0; i < method.Parameters.Length; i++)
                {
                    args[i] = ResolveParameter(method.Parameters[i]);
                }

                method.Method.Invoke(instance, args);
            }

            return instance;
        }

        /// <summary>
        /// 解析单个构造函数/方法参数的依赖：
        /// 简单类型给参数默认值（无默认值的值类型给 default 值，避免向值类型参数传 null）；
        /// 否则按 [DependencyInject] 指定的 Type/Key 或参数声明类型解析。
        /// </summary>
        private object ResolveParameter(ParameterSpec spec)
        {
            Type pType = spec.ParameterType;
            if (IsSimpleType(pType))
            {
                if (spec.HasDefaultValue)
                {
                    return spec.DefaultValue;
                }
                return pType.IsValueType ? Activator.CreateInstance(pType) : null;
            }

            DependencyInjectAttribute attr = spec.Attribute;
            Type resolveType = (attr != null && attr.Type != null) ? attr.Type : pType;
            string resolveKey = attr != null ? attr.Key : null;
            return ResolveCore(resolveType, resolveKey);
        }

        /// <summary>
        /// 解析属性/方法成员的依赖（与参数解析类似；成员本身已通过 [DependencyInject] 过滤）。
        /// 简单类型成员给 default 值（值类型不能赋 null）。
        /// </summary>
        private object ResolveMember(Type memberType, DependencyInjectAttribute attr)
        {
            if (IsSimpleType(memberType))
            {
                return memberType.IsValueType ? Activator.CreateInstance(memberType) : null;
            }

            Type resolveType = (attr != null && attr.Type != null) ? attr.Type : memberType;
            string resolveKey = attr != null ? attr.Key : null;
            return ResolveCore(resolveType, resolveKey);
        }

        /// <summary>
        /// 判断是否为“不应作为服务解析”的简单类型：
        /// 基础类型、枚举、字符串及常用 BCL 值类型（decimal/DateTime/Guid 等不是 IsPrimitive）。
        /// </summary>
        internal static bool IsSimpleType(Type type)
        {
            return type.IsPrimitive || type.IsEnum || type == typeof(string)
                || type == typeof(decimal) || type == typeof(DateTime)
                || type == typeof(DateTimeOffset) || type == typeof(TimeSpan)
                || type == typeof(Guid);
        }

        /// <summary>
        /// 计算并缓存某个实现类型的注入信息（仅做一次昂贵反射）。
        /// 包括：注入范围标志、选中的构造函数及其参数规格、需注入的属性/方法及其特性。
        /// </summary>
        private InjectionInfo ComputeInjectionInfo(Type toType)
        {
            // 1) 读取类上的 [DependencyType]，确定注入范围；无特性则三种都进行。
            DependencyTypeAttribute typeAttr = toType.IsDefined(typeof(DependencyTypeAttribute), true)
                ? toType.GetCustomAttribute<DependencyTypeAttribute>()
                : null;
            bool doCtor = typeAttr == null || typeAttr.Type.HasFlag(DependencyType.Constructor);
            bool doProp = typeAttr == null || typeAttr.Type.HasFlag(DependencyType.Property);
            bool doMethod = typeAttr == null || typeAttr.Type.HasFlag(DependencyType.Method);

            // 2) 选择构造函数。
            ConstructorInfo[] ctors = toType.GetConstructors();
            ConstructorInfo ctor;
            if (doCtor)
            {
                // 优先带 [DependencyInject] 的；否则取参数最多的公共构造函数。
                ctor = ctors.FirstOrDefault(c => c.IsDefined(typeof(DependencyInjectAttribute), true));
                if (ctor == null)
                {
                    if (ctors.Length == 0)
                    {
                        throw new InvalidOperationException(string.Format(
                            "类型 {0} 没有可访问的公共构造函数，无法实例化。", toType.FullName));
                    }

                    ctor = ctors.OrderByDescending(c => c.GetParameters().Length).First();
                }
            }
            else
            {
                // 禁用构造注入时必须有公共无参构造函数，否则给出明确错误（而非隐晦的 MissingMethodException）。
                ctor = ctors.FirstOrDefault(c => c.GetParameters().Length == 0);
                if (ctor == null)
                {
                    throw new InvalidOperationException(string.Format(
                        "类型 {0} 通过 [DependencyType] 禁用了构造函数注入，但没有公共无参构造函数可供实例化。", toType.FullName));
                }
            }

            // 3) 收集带 [DependencyInject] 的可写属性（连同特性一起缓存）。
            PropertyInjection[] props = doProp
                ? toType.GetProperties()
                    .Where(p => p.IsDefined(typeof(DependencyInjectAttribute), true) && p.CanWrite)
                    .Select(p => new PropertyInjection
                    {
                        Property = p,
                        Attribute = p.GetCustomAttribute<DependencyInjectAttribute>()
                    })
                    .ToArray()
                : new PropertyInjection[0];

            // 4) 收集带 [DependencyInject] 的方法（含公共/非公共、实例/静态，连同参数规格一起缓存）。
            MethodInjection[] methods = doMethod
                ? toType.GetMethods(
                        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static)
                    .Where(m => m.IsDefined(typeof(DependencyInjectAttribute), true))
                    .Select(m => new MethodInjection
                    {
                        Method = m,
                        Parameters = BuildParameterSpecs(m.GetParameters())
                    })
                    .ToArray()
                : new MethodInjection[0];

            return new InjectionInfo
            {
                DoConstructor = doCtor,
                Ctor = ctor,
                CtorParameters = doCtor ? BuildParameterSpecs(ctor.GetParameters()) : new ParameterSpec[0],
                InjectProperties = props,
                InjectMethods = methods
            };
        }

        /// <summary>把反射参数信息转换为缓存友好的参数规格（特性/默认值只查一次）。</summary>
        private static ParameterSpec[] BuildParameterSpecs(ParameterInfo[] parameters)
        {
            ParameterSpec[] specs = new ParameterSpec[parameters.Length];
            for (int i = 0; i < parameters.Length; i++)
            {
                ParameterInfo p = parameters[i];
                specs[i] = new ParameterSpec
                {
                    ParameterType = p.ParameterType,
                    Attribute = p.GetCustomAttribute<DependencyInjectAttribute>(),
                    HasDefaultValue = p.HasDefaultValue,
                    DefaultValue = p.HasDefaultValue ? p.DefaultValue : null
                };
            }
            return specs;
        }

        #endregion

        #region 释放管理辅助

        /// <summary>若实例实现了 IDisposable 且满足跟踪条件，则登记到待释放集合（附登记序号）。</summary>
        private void TrackIfDisposable(object instance, bool track)
        {
            if (track && instance is IDisposable d)
            {
                m_disposables.TryAdd(d, Interlocked.Increment(ref m_trackSequence));
            }
        }

        /// <summary>把描述符持有的单例实例（含按闭合类型缓存的）从待释放集合中摘除（不主动 Dispose，交由调用方/GC 处理）。</summary>
        private void UntrackDisposable(DependencyDescriptor descriptor)
        {
            if (descriptor == null)
            {
                return;
            }

            if (descriptor.ToInstance is IDisposable d)
            {
                m_disposables.TryRemove(d, out _);
            }

            foreach (object cached in descriptor.GetCachedInstances())
            {
                if (cached is IDisposable cd)
                {
                    m_disposables.TryRemove(cd, out _);
                }
            }
        }

        /// <summary>容器已释放则抛 ObjectDisposedException，防止释放后误用。</summary>
        private void ThrowIfDisposed()
        {
            if (Interlocked.CompareExchange(ref m_disposed, 0, 0) != 0)
            {
                throw new ObjectDisposedException("Container", "容器已被释放，不能再进行注册或解析操作。");
            }
        }

        #endregion

        #region IDisposable

        /// <summary>
        /// 释放容器：释放所有由容器创建且实现 IDisposable 的实例（默认仅单例；若启用 trackTransients 则含瞬态）。
        /// 注意：用户通过 RegisterSingleton(instance) 显式传入的实例不会被释放（由用户管理其生命周期）。
        /// </summary>
        public void Dispose()
        {
            // 原子置位，保证只释放一次。
            if (Interlocked.Exchange(ref m_disposed, 1) != 0)
            {
                return;
            }

            // 按登记序号倒序释放：后创建的先释放，尽量让依赖方先于被依赖方回收。
            foreach (IDisposable d in m_disposables.OrderByDescending(p => p.Value).Select(p => p.Key))
            {
                try
                {
                    d.Dispose();
                }
                catch
                {
                    // 忽略单个释放异常，继续释放其余实例，避免一个失败阻断全部回收。
                }
            }

            m_disposables.Clear();

            // 释放线程本地存储（清理当前线程的解析栈）。
            if (m_resolveStack != null)
            {
                m_resolveStack.Dispose();
            }
        }

        #endregion

        #region 内部类型

        /// <summary>
        /// 某个实现类型的注入信息缓存（避免重复反射：特性、参数、默认值均只查一次）。
        /// </summary>
        private class InjectionInfo
        {
            /// <summary>是否启用构造函数注入（由 [DependencyType] 决定）。</summary>
            public bool DoConstructor;

            /// <summary>选中的构造函数（带 [DependencyInject] 或参数最多者；禁用构造注入时为无参构造）。</summary>
            public ConstructorInfo Ctor;

            /// <summary>构造函数参数规格（禁用构造注入时为空数组）。</summary>
            public ParameterSpec[] CtorParameters;

            /// <summary>需要注入的属性（带 [DependencyInject] 且可写；禁用属性注入时为空数组）。</summary>
            public PropertyInjection[] InjectProperties;

            /// <summary>需要注入的方法（带 [DependencyInject]；禁用方法注入时为空数组）。</summary>
            public MethodInjection[] InjectMethods;
        }

        /// <summary>单个构造函数/方法参数的缓存规格。</summary>
        private class ParameterSpec
        {
            public Type ParameterType;
            public DependencyInjectAttribute Attribute;
            public bool HasDefaultValue;
            public object DefaultValue;
        }

        /// <summary>单个注入属性的缓存规格。</summary>
        private class PropertyInjection
        {
            public PropertyInfo Property;
            public DependencyInjectAttribute Attribute;
        }

        /// <summary>单个注入方法的缓存规格。</summary>
        private class MethodInjection
        {
            public MethodInfo Method;
            public ParameterSpec[] Parameters;
        }

        #endregion
    }
}
