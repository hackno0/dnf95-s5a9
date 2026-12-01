#nullable disable
#pragma warning disable CS0618, SYSLIB0014
// .NET Framework 4.8 / C# 5. No launcher internals, native DLLs or third-party dependencies.
// This module downloads only to a caller-specified temporary filename. The host MUST retain
// its existing SHA256, archive, manifest and atomic install checks after this task succeeds.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using Timer = System.Threading.Timer;

namespace Dnf90.PvfDownload
{
    public static class ParallelFileDownloader
    {
        public const int MaximumConnections = 6;
        public const int ProgressIntervalMilliseconds = 200;
        private const int BufferBytes = 81920;
        private const int MinimumPartBytes = 524288;
        private const int HeaderTimeoutMilliseconds = 30000;
        private const int ReadTimeoutMilliseconds = 30000;
        private const int MaximumRetriesPerPart = 2;

        // client must use AllowAutoRedirect=false. In particular, construct the existing
        // Win7DownloadHandler, set that property, then pass it to UpdateDownloadClient.Create.
        // The client remains owned by the caller and is never disposed by this module.
        // progress is invoked on a background thread at most five times per second, plus
        // one final completion notification. Its speed argument uses MiB/s.
        public static Task DownloadAsync(HttpClient client, string url, string destination,
            Action<long, long, double> progress, CancellationToken token)
        {
            if (client == null) throw new ArgumentNullException("client");
            if (destination == null) throw new ArgumentNullException("destination");
            Uri uri = ParseDownloadUri(url);
            string fullDestination = Path.GetFullPath(destination);
            return Task.Run(delegate { return DownloadCoreAsync(client, uri, fullDestination, progress, token); }, token);
        }

        private static async Task DownloadCoreAsync(HttpClient client, Uri originalUri, string destination,
            Action<long, long, double> progressCallback, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (File.Exists(destination) || Directory.Exists(destination))
                throw new IOException("下载临时目标已存在，已保留原文件。");
            string parent = Path.GetDirectoryName(destination);
            if (String.IsNullOrEmpty(parent) || !Directory.Exists(parent))
                throw new DirectoryNotFoundException("下载临时目录不存在。");
            string work = Path.Combine(parent, ".dnf90-pvf-" + Guid.NewGuid().ToString("N") + ".work");
            Directory.CreateDirectory(work);
            string assembled = Path.Combine(work, "assembled.tmp");
            ProgressState progress = new ProgressState(progressCallback);
            try
            {
                Probe probe = null;
                try { probe = await ProbeAsync(client, originalUri, token).ConfigureAwait(false); }
                catch (OperationCanceledException) { token.ThrowIfCancellationRequested(); }
                catch (HttpRequestException) { }
                catch (IOException) { }
                catch (TimeoutException) { }

                bool parallelComplete = false;
                if (probe != null && probe.Total >= MinimumPartBytes * 2L)
                {
                    int count = (int)Math.Min(MaximumConnections, probe.Total / MinimumPartBytes);
                    Segment[] segments = CreateSegments(probe.Total, count, work);
                    progress.Reset(probe.Total, segments.Length);
                    Exception firstFailure = null;
                    using (CancellationTokenSource parts = CancellationTokenSource.CreateLinkedTokenSource(token))
                    {
                        Task[] tasks = new Task[segments.Length];
                        for (int i = 0; i < segments.Length; i++)
                        {
                            Segment segment = segments[i];
                            tasks[i] = Task.Run(async delegate
                            {
                                try
                                {
                                    await FetchSegmentAsync(client, probe, segment, progress, parts.Token).ConfigureAwait(false);
                                }
                                catch (Exception ex)
                                {
                                    Interlocked.CompareExchange<Exception>(ref firstFailure, ex, null);
                                    parts.Cancel();
                                    throw;
                                }
                            }, parts.Token);
                        }
                        try
                        {
                            await Task.WhenAll(tasks).ConfigureAwait(false);
                            parallelComplete = true;
                        }
                        catch
                        {
                            token.ThrowIfCancellationRequested();
                            if (firstFailure is LocalFileException) throw firstFailure;
                            if (firstFailure != null && !IsFallbackFailure(firstFailure)) throw firstFailure;
                        }
                    }
                    // All workers have ended before any partial data is removed or fallback begins.
                    if (parallelComplete)
                        await AssembleAsync(segments, assembled, probe.Total, token).ConfigureAwait(false);
                    else
                        DeletePartialFiles(work);
                }

                if (!parallelComplete)
                {
                    await DownloadSingleAsync(client, originalUri, assembled, progress,
                        probe == null ? -1 : probe.Total, token).ConfigureAwait(false);
                }
                token.ThrowIfCancellationRequested();
                if (File.Exists(destination) || Directory.Exists(destination))
                    throw new IOException("下载目标被其他程序占用，已保留原文件。");
                // Both locations share the caller's directory/volume. File.Move never overwrites.
                File.Move(assembled, destination);
                progress.Complete(new FileInfo(destination).Length);
            }
            finally
            {
                progress.Dispose();
                DeleteWorkDirectory(work);
            }
        }

        private static bool IsFallbackFailure(Exception ex)
        {
            return ex is RangeProtocolException || ex is HttpRequestException ||
                ex is TimeoutException || ex is IOException || ex is OperationCanceledException;
        }

        private static Segment[] CreateSegments(long total, int count, string work)
        {
            Segment[] result = new Segment[count];
            long size = total / count;
            long extra = total % count;
            long start = 0;
            for (int i = 0; i < count; i++)
            {
                long length = size + (i < extra ? 1 : 0);
                result[i] = new Segment { Index = i, Start = start, Length = length,
                    File = Path.Combine(work, "part-" + i.ToString("00") + ".tmp") };
                start += length;
            }
            if (start != total) throw new InvalidOperationException("分段长度计算异常。");
            return result;
        }

        private static async Task<Probe> ProbeAsync(HttpClient client, Uri originalUri, CancellationToken token)
        {
            using (OpenedResponse opened = await OpenFollowingAsync(client, originalUri, 0, 0, null, token).ConfigureAwait(false))
            {
                HttpResponseMessage response = opened.Response;
                if (response.StatusCode != HttpStatusCode.PartialContent) return null;
                ContentRangeHeaderValue range = response.Content.Headers.ContentRange;
                if (range == null || !String.Equals(range.Unit, "bytes", StringComparison.OrdinalIgnoreCase) ||
                    !range.From.HasValue || !range.To.HasValue || !range.Length.HasValue ||
                    range.From.Value != 0 || range.To.Value != 0 || range.Length.Value < 1)
                    return null;
                if (response.Content.Headers.ContentLength.HasValue && response.Content.Headers.ContentLength.Value != 1)
                    return null;
                if (!IsIdentityEncoding(response)) return null;
                Identity identity = ReadIdentity(response);
                // Without a validator, parallel responses could describe different versions.
                if (identity == null) return null;
                using (Stream body = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                using (ReadGuard reader = new ReadGuard(response, token))
                {
                    byte[] one = new byte[1];
                    int first = await reader.ReadAsync(body, one, 1).ConfigureAwait(false);
                    if (first != 1) return null;
                    int last = await reader.ReadAsync(body, one, 1).ConfigureAwait(false);
                    if (last != 0) return null;
                }
                return new Probe { Uri = opened.Uri, Total = range.Length.Value, Identity = identity };
            }
        }

        private static async Task FetchSegmentAsync(HttpClient client, Probe probe, Segment segment,
            ProgressState progress, CancellationToken token)
        {
            for (int attempt = 0; ; attempt++)
            {
                token.ThrowIfCancellationRequested();
                long remaining = segment.Length - segment.Done;
                if (remaining == 0) return;
                long from = segment.Start + segment.Done;
                long to = segment.Start + segment.Length - 1;
                try
                {
                    using (HttpRequestMessage request = MakeRequest(probe.Uri, from, to, probe.Identity))
                    using (HttpResponseMessage response = await SendAsync(client, request, token).ConfigureAwait(false))
                    {
                        ValidateRangeResponse(response, from, to, probe.Total, probe.Identity);
                        using (Stream body = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        using (ReadGuard reader = new ReadGuard(response, token))
                        using (FileStream output = OpenPartFile(segment.File, segment.Done))
                        {
                            byte[] buffer = new byte[BufferBytes];
                            while (segment.Done < segment.Length)
                            {
                                int wanted = (int)Math.Min(buffer.Length, segment.Length - segment.Done);
                                int read = await reader.ReadAsync(body, buffer, wanted).ConfigureAwait(false);
                                if (read == 0) throw new IOException("分段响应提前结束。");
                                try { await output.WriteAsync(buffer, 0, read, token).ConfigureAwait(false); }
                                catch (IOException ex) { throw new LocalFileException("写入下载临时文件失败。", ex); }
                                segment.Done += read;
                                progress.Set(segment.Index, segment.Done);
                            }
                            int excess = await reader.ReadAsync(body, buffer, 1).ConfigureAwait(false);
                            if (excess != 0) throw new RangeProtocolException("分段响应超过声明范围。");
                            try { await output.FlushAsync(token).ConfigureAwait(false); }
                            catch (IOException ex) { throw new LocalFileException("保存下载分段失败。", ex); }
                        }
                    }
                    return;
                }
                catch (Exception ex)
                {
                    token.ThrowIfCancellationRequested();
                    if (ex is LocalFileException || ex is RangeProtocolException ||
                        !(ex is HttpRequestException || ex is IOException || ex is TimeoutException || ex is OperationCanceledException) ||
                        attempt >= MaximumRetriesPerPart)
                        throw;
                    // A successfully written prefix is retained only within this run and this
                    // validated object identity. The next request starts at its exact byte offset.
                }
                await Task.Delay(500 * (attempt + 1), token).ConfigureAwait(false);
            }
        }

        private static FileStream OpenPartFile(string path, long committedBytes)
        {
            try
            {
                FileStream stream = new FileStream(path, committedBytes == 0 ? FileMode.Create : FileMode.Open,
                    FileAccess.Write, FileShare.None, BufferBytes, true);
                try
                {
                    if (stream.Length < committedBytes) throw new IOException("下载分段文件长度异常。");
                    stream.SetLength(committedBytes);
                    stream.Position = committedBytes;
                    return stream;
                }
                catch { stream.Dispose(); throw; }
            }
            catch (IOException ex) { throw new LocalFileException("无法创建或恢复下载分段。", ex); }
            catch (UnauthorizedAccessException ex) { throw new LocalFileException("下载目录不可写。", ex); }
        }

        private static async Task AssembleAsync(Segment[] segments, string destination, long total, CancellationToken token)
        {
            using (FileStream output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, BufferBytes, true))
            {
                byte[] buffer = new byte[BufferBytes];
                long written = 0;
                for (int i = 0; i < segments.Length; i++)
                {
                    Segment segment = segments[i];
                    if (segment.Done != segment.Length || new FileInfo(segment.File).Length != segment.Length)
                        throw new IOException("下载分段长度不符，已停止拼合。");
                    using (FileStream input = new FileStream(segment.File, FileMode.Open, FileAccess.Read, FileShare.Read, BufferBytes, true))
                    {
                        int read;
                        while ((read = await input.ReadAsync(buffer, 0, buffer.Length, token).ConfigureAwait(false)) != 0)
                        {
                            await output.WriteAsync(buffer, 0, read, token).ConfigureAwait(false);
                            written += read;
                        }
                    }
                }
                if (written != total || output.Length != total)
                    throw new IOException("下载拼合总长度不符。");
                await output.FlushAsync(token).ConfigureAwait(false);
            }
        }

        private static async Task DownloadSingleAsync(HttpClient client, Uri originalUri, string destination,
            ProgressState progress, long expectedTotal, CancellationToken token)
        {
            for (int attempt = 0; ; attempt++)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    using (OpenedResponse opened = await OpenFollowingAsync(client, originalUri, null, null, null, token).ConfigureAwait(false))
                    {
                        HttpResponseMessage response = opened.Response;
                        response.EnsureSuccessStatusCode();
                        if (response.StatusCode != HttpStatusCode.OK || !IsIdentityEncoding(response) ||
                            response.Content.Headers.ContentRange != null)
                            throw new RangeProtocolException("完整下载响应无效。");
                        long total = response.Content.Headers.ContentLength ?? -1;
                        if (expectedTotal >= 0 && total >= 0 && total != expectedTotal)
                            throw new RangeProtocolException("完整下载对象长度已变化，请重新检查更新版本。");
                        if (expectedTotal < 0 && total >= 0) expectedTotal = total;
                        if (total < 0 && expectedTotal >= 0) total = expectedTotal;
                        progress.Reset(total, 1);
                        using (Stream body = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        using (ReadGuard reader = new ReadGuard(response, token))
                        using (FileStream output = OpenPartFile(destination, 0))
                        {
                            byte[] buffer = new byte[BufferBytes];
                            long done = 0;
                            int read;
                            while ((read = await reader.ReadAsync(body, buffer, buffer.Length).ConfigureAwait(false)) != 0)
                            {
                                if (total >= 0 && read > total - done)
                                    throw new RangeProtocolException("完整下载超过声明长度。");
                                try { await output.WriteAsync(buffer, 0, read, token).ConfigureAwait(false); }
                                catch (IOException ex) { throw new LocalFileException("写入完整下载临时文件失败。", ex); }
                                done = checked(done + read);
                                progress.Set(0, done);
                            }
                            if (total >= 0 && done != total) throw new IOException("完整下载提前结束。");
                            try { await output.FlushAsync(token).ConfigureAwait(false); }
                            catch (IOException ex) { throw new LocalFileException("保存完整下载临时文件失败。", ex); }
                        }
                    }
                    return;
                }
                catch (Exception ex)
                {
                    token.ThrowIfCancellationRequested();
                    if (ex is LocalFileException || ex is RangeProtocolException ||
                        !(ex is HttpRequestException || ex is IOException || ex is TimeoutException || ex is OperationCanceledException) ||
                        attempt >= 1)
                        throw;
                }
                await Task.Delay(500, token).ConfigureAwait(false);
            }
        }

        private static void ValidateRangeResponse(HttpResponseMessage response, long from, long to, long total, Identity identity)
        {
            if ((int)response.StatusCode == 408 || (int)response.StatusCode == 429 || (int)response.StatusCode >= 500)
                throw new HttpRequestException("下载节点暂时不可用。");
            if (response.StatusCode != HttpStatusCode.PartialContent)
                throw new RangeProtocolException("下载节点不再支持当前分段请求。");
            ContentRangeHeaderValue range = response.Content.Headers.ContentRange;
            if (range == null || !String.Equals(range.Unit, "bytes", StringComparison.OrdinalIgnoreCase) ||
                !range.From.HasValue || !range.To.HasValue || !range.Length.HasValue ||
                range.From.Value != from || range.To.Value != to || range.Length.Value != total)
                throw new RangeProtocolException("下载节点返回了不同的分段范围。");
            long length = to - from + 1;
            if (response.Content.Headers.ContentLength.HasValue && response.Content.Headers.ContentLength.Value != length)
                throw new RangeProtocolException("下载节点分段长度不符。");
            if (!IsIdentityEncoding(response) || !IdentityMatches(response, identity))
                throw new RangeProtocolException("下载对象已变化或编码不适合分段。");
        }

        private static HttpRequestMessage MakeRequest(Uri uri, long? from, long? to, Identity identity)
        {
            HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue("identity"));
            if (from.HasValue)
            {
                request.Headers.Range = new RangeHeaderValue(from, to);
                if (identity != null)
                {
                    if (identity.ETag != null) request.Headers.IfRange = new RangeConditionHeaderValue(new EntityTagHeaderValue(identity.ETag));
                    else request.Headers.IfRange = new RangeConditionHeaderValue(identity.LastModified.Value);
                }
            }
            return request;
        }

        private static async Task<OpenedResponse> OpenFollowingAsync(HttpClient client, Uri first, long? from,
            long? to, Identity identity, CancellationToken token)
        {
            Uri current = first;
            for (int hop = 0; ; hop++)
            {
                token.ThrowIfCancellationRequested();
                using (HttpRequestMessage request = MakeRequest(current, from, to, identity))
                {
                    HttpResponseMessage response = await SendAsync(client, request, token).ConfigureAwait(false);
                    int code = (int)response.StatusCode;
                    if (code != 301 && code != 302 && code != 303 && code != 307 && code != 308)
                    {
                        // An ordinary HttpClientHandler reports its actual redirect endpoint.
                        // The current Win7 handler does not, so caller must disable auto-redirect.
                        Uri reported = response.RequestMessage == null ? null : response.RequestMessage.RequestUri;
                        Uri finalUri = reported != null && reported.IsAbsoluteUri ? ParseDownloadUri(reported.AbsoluteUri) : current;
                        RequireSafeRedirect(current, finalUri);
                        return new OpenedResponse { Response = response, Uri = finalUri };
                    }
                    Uri location = response.Headers.Location;
                    response.Dispose();
                    if (location == null || hop >= 5)
                        throw new IOException("下载重定向缺少地址或次数过多。");
                    Uri next = location.IsAbsoluteUri ? location : new Uri(current, location);
                    next = ParseDownloadUri(next.AbsoluteUri);
                    RequireSafeRedirect(current, next);
                    current = next;
                }
            }
        }

        private static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpRequestMessage request, CancellationToken token)
        {
            using (CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                timeout.CancelAfter(HeaderTimeoutMilliseconds);
                Task<HttpResponseMessage> send = client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                Task expired = Task.Delay(HeaderTimeoutMilliseconds, token);
                Task winner = await Task.WhenAny(send, expired).ConfigureAwait(false);
                if (winner != send)
                {
                    timeout.Cancel();
                    // Observe and dispose a late response even for handlers with imperfect cancellation.
                    Ignore(send.ContinueWith(delegate(Task<HttpResponseMessage> later)
                    {
                        if (later.Status == TaskStatus.RanToCompletion) later.Result.Dispose();
                        else { var ignored = later.Exception; }
                    }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default));
                    token.ThrowIfCancellationRequested();
                    throw new TimeoutException("下载连接超时。");
                }
                try { return await send.ConfigureAwait(false); }
                catch (OperationCanceledException)
                {
                    token.ThrowIfCancellationRequested();
                    if (timeout.IsCancellationRequested) throw new TimeoutException("下载连接超时。");
                    throw;
                }
            }
        }

        private static Identity ReadIdentity(HttpResponseMessage response)
        {
            EntityTagHeaderValue etag = response.Headers.ETag;
            if (etag != null && !etag.IsWeak && etag.Tag != "*") return new Identity { ETag = etag.Tag };
            DateTimeOffset? modified = response.Content.Headers.LastModified;
            if (modified.HasValue) return new Identity { LastModified = modified.Value };
            return null;
        }

        private static void Ignore(Task observedContinuation) { }

        private static bool IdentityMatches(HttpResponseMessage response, Identity identity)
        {
            if (identity.ETag != null)
            {
                EntityTagHeaderValue current = response.Headers.ETag;
                return current != null && !current.IsWeak && String.Equals(current.Tag, identity.ETag, StringComparison.Ordinal);
            }
            DateTimeOffset? modified = response.Content.Headers.LastModified;
            return modified.HasValue && identity.LastModified.HasValue && modified.Value == identity.LastModified.Value;
        }

        private static bool IsIdentityEncoding(HttpResponseMessage response)
        {
            foreach (string coding in response.Content.Headers.ContentEncoding)
                if (!String.Equals(coding, "identity", StringComparison.OrdinalIgnoreCase)) return false;
            return true;
        }

        private static Uri ParseDownloadUri(string url)
        {
            Uri uri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri) ||
                !(uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) ||
                !String.IsNullOrEmpty(uri.UserInfo) || !String.IsNullOrEmpty(uri.Fragment))
                throw new ArgumentException("下载地址必须是有效的HTTP/HTTPS文件地址。");
            return uri;
        }

        private static void RequireSafeRedirect(Uri from, Uri to)
        {
            if (from.Scheme == Uri.UriSchemeHttps && to.Scheme != Uri.UriSchemeHttps)
                throw new IOException("拒绝将HTTPS下载降级为HTTP。");
        }

        private static void DeletePartialFiles(string directory)
        {
            foreach (string file in Directory.GetFiles(directory)) File.Delete(file);
        }

        private static void DeleteWorkDirectory(string work)
        {
            // work is a fresh GUID directory created by this operation, never caller data.
            // Cleanup errors do not hide the original failure or turn a completed download into a failure.
            try { if (Directory.Exists(work)) Directory.Delete(work, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private sealed class Segment
        {
            public int Index;
            public long Start;
            public long Length;
            public long Done;
            public string File;
        }

        private sealed class Probe
        {
            public Uri Uri;
            public long Total;
            public Identity Identity;
        }

        private sealed class Identity
        {
            public string ETag;
            public DateTimeOffset? LastModified;
        }

        private sealed class OpenedResponse : IDisposable
        {
            public Uri Uri;
            public HttpResponseMessage Response;
            public void Dispose() { if (Response != null) Response.Dispose(); }
        }

        private sealed class RangeProtocolException : IOException
        {
            public RangeProtocolException(string message) : base(message) { }
        }

        private sealed class LocalFileException : IOException
        {
            public LocalFileException(string message, Exception inner) : base(message, inner) { }
        }

        // One reusable idle timer per response, rather than allocating an uncancelled
        // Task.Delay timer for every 4-16KiB TLS read. Closing the response also interrupts
        // the existing Win7 stream's synchronous worker read when cancellation arrives.
        private sealed class ReadGuard : IDisposable
        {
            private readonly HttpResponseMessage response;
            private readonly CancellationToken token;
            private readonly CancellationTokenRegistration registration;
            private readonly Timer timer;
            private readonly object gate = new object();
            private bool reading;
            private bool timedOut;
            private bool disposed;
            public ReadGuard(HttpResponseMessage message, CancellationToken cancellation)
            {
                response = message;
                token = cancellation;
                timer = new Timer(delegate { Expire(); }, null, Timeout.Infinite, Timeout.Infinite);
                registration = token.Register(delegate { Close(); });
            }
            public async Task<int> ReadAsync(Stream body, byte[] buffer, int count)
            {
                token.ThrowIfCancellationRequested();
                lock (gate)
                {
                    if (disposed) throw new ObjectDisposedException("ReadGuard");
                    reading = true;
                    timedOut = false;
                    timer.Change(ReadTimeoutMilliseconds, Timeout.Infinite);
                }
                try
                {
                    int result = await body.ReadAsync(buffer, 0, count, token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    lock (gate) { if (timedOut) throw new TimeoutException("下载读取超时。"); }
                    return result;
                }
                catch
                {
                    token.ThrowIfCancellationRequested();
                    lock (gate) { if (timedOut) throw new TimeoutException("下载读取超时。"); }
                    throw;
                }
                finally
                {
                    lock (gate)
                    {
                        reading = false;
                        if (!disposed) timer.Change(Timeout.Infinite, Timeout.Infinite);
                    }
                }
            }
            private void Expire()
            {
                lock (gate)
                {
                    if (disposed || !reading) return;
                    timedOut = true;
                }
                Close();
            }
            private void Close()
            {
                try { response.Dispose(); }
                catch (IOException) { }
                catch (ObjectDisposedException) { }
            }
            public void Dispose()
            {
                lock (gate)
                {
                    if (disposed) return;
                    disposed = true;
                }
                timer.Dispose();
                registration.Dispose();
            }
        }

        private sealed class ProgressState : IDisposable
        {
            private readonly Action<long, long, double> callback;
            private readonly object gate = new object();
            private readonly Stopwatch clock = Stopwatch.StartNew();
            private readonly Timer timer;
            private long[] counts = new long[1];
            private long total = -1;
            private long reportedHighWater;
            private bool stopped;
            public ProgressState(Action<long, long, double> action)
            {
                callback = action;
                if (action != null) timer = new Timer(delegate { Tick(); }, null,
                    ProgressIntervalMilliseconds, ProgressIntervalMilliseconds);
            }
            public void Reset(long length, int parts)
            {
                lock (gate)
                {
                    counts = new long[parts];
                    total = length;
                    clock.Restart();
                }
            }
            public void Set(int part, long done)
            {
                long[] current = counts;
                if (part < 0 || part >= current.Length) throw new InvalidOperationException("下载进度分段索引无效。");
                Interlocked.Exchange(ref current[part], done);
            }
            private void Tick()
            {
                lock (gate)
                {
                    if (stopped || callback == null) return;
                    long value = 0;
                    for (int i = 0; i < counts.Length; i++) value += Interlocked.Read(ref counts[i]);
                    TryReport(value, total);
                }
            }
            private void TryReport(long done, long size)
            {
                // A clean single-connection fallback repeats bytes already received before
                // the failed parallel attempt. Keep the visible progress at its high-water
                // mark until the new clean transfer catches up, rather than jumping backwards.
                // Speed still uses actual bytes of the current attempt, not this display floor.
                double speed = done / 1048576.0 / Math.Max(0.1, clock.Elapsed.TotalSeconds);
                long shown = Math.Max(reportedHighWater, done);
                if (size >= 0) shown = Math.Min(shown, size);
                reportedHighWater = shown;
                try { callback(shown, size, speed); }
                catch { } // A UI notification must not corrupt a correctly downloaded temporary file.
            }
            public void Complete(long length)
            {
                Dispose();
                if (callback != null) TryReport(length, length);
            }
            public void Dispose()
            {
                lock (gate)
                {
                    if (stopped) return;
                    stopped = true;
                }
                if (timer != null)
                {
                    using (ManualResetEvent finished = new ManualResetEvent(false))
                    {
                        if (timer.Dispose(finished)) finished.WaitOne();
                    }
                }
            }
        }
    }
}

