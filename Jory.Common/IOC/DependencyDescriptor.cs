using System;
using System.Collections.Concurrent;
using System.Collections.Generic;

namespace Jory.IOC
{
    /// <summary>
    /// 依赖描述符：承载“一条注册记录”的全部元信息。
    /// 它描述了“服务抽象(FromType)”对应的“实现(ToType / ToInstance)”、生命周期、工厂与回调等。
    /// </summary>
    public class DependencyDescriptor
    {
        /// <summary>
        /// 以“已有实例”初始化一条单例注册。
        /// 常用于把外部创建好的对象直接作为单例托管给容器。
        /// </summary>
        /// <param name="fromType">服务抽象类型。</param>
        /// <param name="instance">已创建好的实例（将作为单例缓存）。</param>
        public DependencyDescriptor(Type fromType, object instance)
        {
            if (fromType == null)
            {
                throw new ArgumentNullException("fromType");
            }
            if (instance == null)
            {
                throw new ArgumentNullException("instance");
            }

            this.FromType = fromType;
            this.ToInstance = instance;
            this.Lifetime = Lifetime.Singleton;   // 持有实例即视为单例
            this.ToType = instance.GetType();     // 实现类型取实例的实际类型
        }

        /// <summary>
        /// 以“抽象类型 + 实现类型 + 生命周期”初始化一条完整注册。
        /// 适用于类型映射（如接口 -> 实现类），且由容器负责实例化。
        /// </summary>
        /// <param name="fromType">服务抽象类型。</param>
        /// <param name="toType">实现类型（容器需要实例化时使用）。</param>
        /// <param name="lifetime">生命周期（单例 / 瞬态）。</param>
        public DependencyDescriptor(Type fromType, Type toType, Lifetime lifetime)
        {
            if (fromType == null)
            {
                throw new ArgumentNullException("fromType");
            }
            if (toType == null)
            {
                throw new ArgumentNullException("toType");
            }

            this.FromType = fromType;
            this.Lifetime = lifetime;
            this.ToType = toType;
        }

        /// <summary>
        /// 以“抽象类型 + 生命周期”初始化一条描述符，配合 <see cref="ImplementationFactory"/> 使用。
        /// 主要供工厂注册（RegisterSingleton/RegisterTransient 的 func 重载）使用：实例由工厂创建，
        /// 因此 ToType 不参与实例化，此处设为 fromType 仅作占位（避免错误地匹配到 (Type, object) 重载，
        /// 把 Lifetime 枚举值装箱为单例实例——那会导致工厂委托永不执行、解析返回一个枚举值）。
        /// </summary>
        /// <param name="fromType">服务抽象类型。</param>
        /// <param name="lifetime">生命周期（单例 / 瞬态）。</param>
        public DependencyDescriptor(Type fromType, Lifetime lifetime)
        {
            if (fromType == null)
            {
                throw new ArgumentNullException("fromType");
            }

            this.FromType = fromType;
            this.Lifetime = lifetime;
            this.ToType = fromType;   // 工厂场景下不参与实例化，占位
        }

        /// <summary>
        /// 以“抽象类型”初始化一条最简描述。主要用于反注册、查询等场景的键匹配。
        /// </summary>
        /// <param name="fromType">服务抽象类型。</param>
        public DependencyDescriptor(Type fromType)
        {
            if (fromType == null)
            {
                throw new ArgumentNullException("fromType");
            }

            this.FromType = fromType;
        }

        /// <summary>注册的服务抽象类型（如接口、基类）。只读。</summary>
        public Type FromType { get; }

        /// <summary>
        /// 实例化工厂委托。当不为 null 时，解析将优先调用它来创建实例，
        /// 从而完全覆盖 ToType 的默认构造流程（适合需要复杂初始化逻辑的场景）。
        /// </summary>
        public Func<IResolver, object> ImplementationFactory { get; set; }

        /// <summary>生命周期：Singleton（单例）或 Transient（瞬态）。只读。</summary>
        public Lifetime Lifetime { get; }

        /// <summary>
        /// 解析完成后的回调。
        /// <para>说明：已直接注册的实例不会触发；单例经由 Create 创建时仅触发一次；瞬态每次解析都触发。</para>
        /// </summary>
        public Action<object> OnResolved { get; set; }

        /// <summary>
        /// 用户显式注册的单例实例（仅由 (Type, object) 构造函数写入）。
        /// 容器自行创建的单例不写这里，而是按“请求类型”存入内部缓存（见 m_singletonCache），
        /// 以支持开放泛型注册下每个闭合类型各持一个单例。
        /// </summary>
        public object ToInstance { get; private set; }

        /// <summary>实现类型（容器需要实例化时使用的类型）。只读。</summary>
        public Type ToType { get; }

        /// <summary>
        /// 容器创建的单例缓存：键 = 请求的服务类型（闭合泛型时为具体闭合类型）。
        /// ConcurrentDictionary 的读取自带内存屏障，锁外读取安全。
        /// </summary>
        private readonly ConcurrentDictionary<Type, object> m_singletonCache
            = new ConcurrentDictionary<Type, object>();

        /// <summary>容器创建单例时使用的私有锁对象（不暴露给外部，避免外部代码锁同一对象）。</summary>
        internal object SyncRoot { get; } = new object();

        /// <summary>尝试读取指定请求类型已缓存的单例。</summary>
        internal bool TryGetCachedInstance(Type serviceType, out object instance)
        {
            return m_singletonCache.TryGetValue(serviceType, out instance);
        }

        /// <summary>缓存指定请求类型的单例（由 Container 在 SyncRoot 锁内调用）。</summary>
        internal void CacheInstance(Type serviceType, object instance)
        {
            m_singletonCache[serviceType] = instance;
        }

        /// <summary>获取所有已缓存单例的快照（供容器反注册/覆盖时摘除释放跟踪）。</summary>
        internal IEnumerable<object> GetCachedInstances()
        {
            return m_singletonCache.Values;
        }
    }
}
