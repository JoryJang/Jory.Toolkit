using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Jory.Communication
{
    /// <summary>
    /// HTTP 通信：请求-响应模型，没有服务端主动推送。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 约定 <see cref="CommBase.SendAsync"/> 表示"POST 到 BaseUrl"，响应体经 <see cref="CommBase.DataReceived"/> 抛回，
    /// 便于与其它协议统一订阅；需要拿返回值时直接用 <see cref="GetAsync"/> / <see cref="PostAsync"/> / <see cref="RequestAsync"/>。
    /// </para>
    /// <para>
    /// .NET Framework 4.5.2 没有 SocketsHttpHandler，连接池老化改用
    /// <see cref="ServicePoint.ConnectionLeaseTimeout"/> 控制，避免 DNS 变更后长期复用旧连接。
    /// </para>
    /// </remarks>
    public sealed class HttpComm : CommBase
    {
        /// <summary>规范化后的基地址，始终以 '/' 结尾</summary>
        private readonly string _baseUrl;

        /// <summary>当前 HttpClient，未打开时为 null</summary>
        private HttpClient _http;

        /// <summary>以基地址创建 HTTP 通信</summary>
        /// <param name="baseUrl">基地址，如 http://127.0.0.1:8080/api/</param>
        /// <param name="timeout">请求超时，为 null 时取 10 秒</param>
        /// <exception cref="ArgumentException"><paramref name="baseUrl"/> 为空</exception>
        public HttpComm(string baseUrl, TimeSpan? timeout = null)
            : base("HTTP " + baseUrl)
        {
            if (string.IsNullOrWhiteSpace(baseUrl)) throw new ArgumentException("baseUrl 不能为空", "baseUrl");

            _baseUrl = baseUrl.TrimEnd('/') + "/";
            Timeout = timeout ?? TimeSpan.FromSeconds(10);
            PooledConnectionLifetime = TimeSpan.FromMinutes(5);
        }

        /// <summary>请求超时，打开之前设置</summary>
        public TimeSpan Timeout { get; set; }

        /// <summary>连接池租约时长，替代 SocketsHttpHandler.PooledConnectionLifetime，打开之前设置</summary>
        public TimeSpan PooledConnectionLifetime { get; set; }

        /// <summary>是否发送 Expect: 100-continue 头；负载已在内存中，默认关闭以减少一次往返</summary>
        public bool Expect100Continue { get; set; }

        /// <summary>规范化后的基地址</summary>
        public string BaseUrl
        {
            get { return _baseUrl; }
        }

        /// <summary>创建 HttpClient 并配置连接池老化</summary>
        /// <param name="ct">未使用，创建客户端为同步动作</param>
        /// <returns>已完成的 Task</returns>
        protected override Task OpenCoreAsync(CancellationToken ct)
        {
            if (Timeout <= TimeSpan.Zero) throw new ArgumentOutOfRangeException("Timeout", "超时必须为正时长。");

            var http = new HttpClient(new HttpClientHandler(), true);
            http.Timeout = Timeout;
            _http = http;

            ApplyConnectionLease();
            return Task.FromResult(true);
        }

        /// <summary>释放 HttpClient</summary>
        /// <returns>已完成的 Task</returns>
        protected override Task CloseCoreAsync()
        {
            HttpClient http = _http;
            _http = null;
            if (http != null) http.Dispose();
            return Task.FromResult(true);
        }

        /// <summary>把数据 POST 到 BaseUrl，响应体经 DataReceived 抛回</summary>
        /// <param name="data">请求体</param>
        /// <param name="ct">取消令牌</param>
        /// <returns>已完成的 Task</returns>
        /// <exception cref="HttpRequestException">响应状态非成功</exception>
        protected override async Task SendCoreAsync(byte[] data, CancellationToken ct)
        {
            HttpClient http = _http;
            if (http == null) throw new InvalidOperationException(Name + " 未打开。");

            using (var request = new HttpRequestMessage(HttpMethod.Post, new Uri(_baseUrl)))
            {
                request.Headers.ExpectContinue = Expect100Continue;
                request.Content = new ByteArrayContent(data);

                using (HttpResponseMessage response = await http.SendAsync(request, ct).ConfigureAwait(false))
                {
                    response.EnsureSuccessStatusCode();
                    byte[] body = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                    RaiseData(body, _baseUrl);
                }
            }
        }

        /// <summary>发送 GET 请求并返回响应体</summary>
        /// <param name="relative">相对路径，为空时请求 BaseUrl</param>
        /// <param name="ct">取消令牌</param>
        /// <returns>响应体字节</returns>
        public Task<byte[]> GetAsync(string relative, CancellationToken ct = default(CancellationToken))
        {
            return RequestAsync(HttpMethod.Get, relative, null, ct);
        }

        /// <summary>发送 POST 请求并返回响应体</summary>
        /// <param name="relative">相对路径，为空时请求 BaseUrl</param>
        /// <param name="body">请求体，可为 null</param>
        /// <param name="ct">取消令牌</param>
        /// <returns>响应体字节</returns>
        public Task<byte[]> PostAsync(string relative, byte[] body, CancellationToken ct = default(CancellationToken))
        {
            return RequestAsync(HttpMethod.Post, relative, body, ct);
        }

        /// <summary>发送任意方法的请求并返回响应体（不经过 DataReceived）</summary>
        /// <param name="method">HTTP 方法</param>
        /// <param name="relative">相对路径，为空时请求 BaseUrl</param>
        /// <param name="body">请求体，可为 null</param>
        /// <param name="ct">取消令牌</param>
        /// <returns>响应体字节</returns>
        /// <exception cref="ArgumentNullException"><paramref name="method"/> 为 null</exception>
        /// <exception cref="InvalidOperationException">实例未打开</exception>
        /// <exception cref="HttpRequestException">响应状态非成功</exception>
        public async Task<byte[]> RequestAsync(HttpMethod method, string relative, byte[] body,
            CancellationToken ct = default(CancellationToken))
        {
            if (method == null) throw new ArgumentNullException("method");

            HttpClient http = _http;
            if (!IsOpen || http == null) throw new InvalidOperationException(Name + " 未打开。");

            Uri target = string.IsNullOrEmpty(relative) ? new Uri(_baseUrl) : new Uri(new Uri(_baseUrl), relative);

            using (var request = new HttpRequestMessage(method, target))
            {
                request.Headers.ExpectContinue = Expect100Continue;
                if (body != null) request.Content = new ByteArrayContent(body);

                using (HttpResponseMessage response = await http.SendAsync(request, ct).ConfigureAwait(false))
                {
                    response.EnsureSuccessStatusCode();
                    return await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                }
            }
        }

        /// <summary>释放 HttpClient，重复调用无副作用</summary>
        protected override void DisposeCore()
        {
            HttpClient http = _http;
            _http = null;
            if (http != null) http.Dispose();
        }

        /// <summary>按 PooledConnectionLifetime 设置 ServicePoint 的连接租约，替代 SocketsHttpHandler 的老化控制</summary>
        private void ApplyConnectionLease()
        {
            if (PooledConnectionLifetime <= TimeSpan.Zero) return;

            Uri uri;
            if (!Uri.TryCreate(_baseUrl, UriKind.Absolute, out uri)) return;

            try
            {
                ServicePoint servicePoint = ServicePointManager.FindServicePoint(uri);
                if (servicePoint == null) return;

                long milliseconds = (long)PooledConnectionLifetime.TotalMilliseconds;
                if (milliseconds > int.MaxValue) milliseconds = int.MaxValue;
                servicePoint.ConnectionLeaseTimeout = (int)milliseconds;
            }
            catch (Exception)
            {
                // 连接租约只是性能优化，设置失败不应影响打开
            }
        }
    }
}
