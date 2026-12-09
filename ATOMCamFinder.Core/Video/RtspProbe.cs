using System.Diagnostics;
using System.Net.Sockets;
using System.Text;

namespace ATOMCamFinder.Core.Video;

/// <summary>
/// 接続に失敗したときの原因調べ。RTSP サーバーと直接やり取りし、各段階の返事と時間をログに残す。
/// OPTIONS → DESCRIBE → SETUP（TCP で受ける）→ PLAY → 最初の映像データ（RTP）が届くまで → TEARDOWN。
/// 「つながらない」「断られた」「返事は正常だが映像データが来ない」を見分けるため。
/// </summary>
public static class RtspProbe
{
    private sealed record Response(string Status, Dictionary<string, string> Headers, string Body);

    public static void LogResponse(string url, Action<string> log)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return;
        int port = uri.Port > 0 ? uri.Port : 554;
        var sw = Stopwatch.StartNew();
        try
        {
            using var client = new TcpClient();
            if (!client.ConnectAsync(uri.Host, port).Wait(3000))
            {
                log($"[調査] {uri.Host}:{port} に TCP でつながりません（3 秒で打ち切り）");
                return;
            }
            log($"[調査] TCP でつながりました（{sw.ElapsedMilliseconds} ms）");

            using var stream = client.GetStream();
            stream.ReadTimeout = 3000;
            stream.WriteTimeout = 3000;
            int cseq = 1;

            Response? Send(string method, string target, string extra)
            {
                sw.Restart();
                string req = $"{method} {target} RTSP/1.0\r\nCSeq: {cseq++}\r\nUser-Agent: ATOMCamFinder-probe\r\n{extra}\r\n";
                var bytes = Encoding.ASCII.GetBytes(req);
                stream.Write(bytes, 0, bytes.Length);
                var res = ReadResponse(stream);
                log(res != null
                    ? $"[調査] {method}: {res.Status}（{sw.ElapsedMilliseconds} ms）"
                    : $"[調査] {method}: 返事がありません（{sw.ElapsedMilliseconds} ms）");
                return res;
            }

            if (Send("OPTIONS", url, "") is not { } opt || !opt.Status.Contains(" 200")) return;
            if (Send("DESCRIBE", url, "Accept: application/sdp\r\n") is not { } desc || !desc.Status.Contains(" 200")) return;

            // 映像のトラックの制御 URL（SDP の a=control）
            string baseUrl = desc.Headers.GetValueOrDefault("content-base") ?? url;
            string? control = null;
            bool inVideo = false;
            foreach (var line in desc.Body.Split('\n').Select(l => l.Trim()))
            {
                if (line.StartsWith("m=")) inVideo = line.StartsWith("m=video");
                else if (inVideo && line.StartsWith("a=control:")) { control = line["a=control:".Length..]; break; }
            }
            string trackUrl = control == null || control == "*" ? baseUrl
                : control.StartsWith("rtsp://") ? control
                : baseUrl.TrimEnd('/') + "/" + control;

            if (Send("SETUP", trackUrl, "Transport: RTP/AVP/TCP;unicast;interleaved=0-1\r\n") is not { } setup || !setup.Status.Contains(" 200")) return;
            string session = (setup.Headers.GetValueOrDefault("session") ?? "").Split(';')[0].Trim();

            // PLAY は返事と映像データ（'$' で始まる TCP に埋め込まれた RTP）が混ざって届くので、
            // 8 秒の間に「返事が来たか・いつか」「映像データが来たか・いつか・どれだけか」を別々に記録する。
            sw.Restart();
            var playReq = Encoding.ASCII.GetBytes(
                $"PLAY {baseUrl} RTSP/1.0\r\nCSeq: {cseq++}\r\nUser-Agent: ATOMCamFinder-probe\r\nSession: {session}\r\nRange: npt=0.000-\r\n\r\n");
            stream.Write(playReq, 0, playReq.Length);

            stream.ReadTimeout = 1000;
            long bytesRead = 0;
            long firstDataMs = -1, replyMs = -1;
            string? replyLine = null;
            var marker = Encoding.ASCII.GetBytes("RTSP/1.0 ");
            var buf = new byte[65536];
            while (sw.ElapsedMilliseconds < 8000)
            {
                int n;
                try { n = stream.Read(buf, 0, buf.Length); }
                catch (IOException) { continue; } // 1 秒何も来なければもう一度待つ
                if (n <= 0) { log($"[調査] PLAY の後にサーバーが接続を切りました（{sw.ElapsedMilliseconds} ms）"); break; }

                if (replyMs < 0)
                {
                    int at = buf.AsSpan(0, n).IndexOf(marker);
                    if (at >= 0)
                    {
                        replyMs = sw.ElapsedMilliseconds;
                        int eol = Array.IndexOf(buf, (byte)'\r', at, n - at);
                        replyLine = Encoding.ASCII.GetString(buf, at, (eol > at ? eol : Math.Min(n, at + 40)) - at);
                    }
                }
                if (firstDataMs < 0 && Array.IndexOf(buf, (byte)'$', 0, n) >= 0) firstDataMs = sw.ElapsedMilliseconds;
                bytesRead += n;

                // 返事も映像も確認できて 3 秒たったら十分
                if (replyMs >= 0 && firstDataMs >= 0 && sw.ElapsedMilliseconds > 3000) break;
            }

            log(replyMs >= 0
                ? $"[調査] PLAY の返事: {replyLine}（{replyMs} ms）"
                : $"[調査] PLAY の返事: {sw.ElapsedMilliseconds} ms 待っても来ません");
            log(firstDataMs >= 0
                ? $"[調査] 映像データ: 最初の到着 {firstDataMs} ms、{sw.ElapsedMilliseconds} ms で {bytesRead / 1024} KB"
                : $"[調査] 映像データ: {sw.ElapsedMilliseconds} ms 待っても届きません（受信 {bytesRead} バイト）");

            stream.ReadTimeout = 2000;
            try
            {
                var req = Encoding.ASCII.GetBytes($"TEARDOWN {baseUrl} RTSP/1.0\r\nCSeq: {cseq++}\r\nSession: {session}\r\n\r\n");
                stream.Write(req, 0, req.Length);
            }
            catch (IOException)
            {
            }
        }
        catch (Exception ex)
        {
            log($"[調査] 失敗: {ex.GetBaseException().Message}（{sw.ElapsedMilliseconds} ms）");
        }
    }

    private static string? ReadLine(NetworkStream s)
    {
        var sb = new StringBuilder();
        try
        {
            while (true)
            {
                int b = s.ReadByte();
                if (b < 0) return sb.Length > 0 ? sb.ToString() : null;
                if (b == '\n') return sb.ToString().TrimEnd('\r');
                sb.Append((char)b);
                if (sb.Length > 1000) return sb.ToString();
            }
        }
        catch (IOException)
        {
            return sb.Length > 0 ? sb.ToString() : null;
        }
    }

    /// <summary>返事（1 行目・ヘッダー・本文）を読む。途中に混ざる映像データ（'$' で始まる）は読み飛ばす。</summary>
    private static Response? ReadResponse(NetworkStream s)
    {
        string? status;
        while (true)
        {
            status = ReadLine(s);
            if (status == null) return null;
            if (status.StartsWith("RTSP/")) break;
        }

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        while (true)
        {
            string? line = ReadLine(s);
            if (string.IsNullOrEmpty(line)) break;
            int c = line.IndexOf(':');
            if (c > 0) headers[line[..c].Trim().ToLowerInvariant()] = line[(c + 1)..].Trim();
        }

        int len = int.TryParse(headers.GetValueOrDefault("content-length"), out var l) ? l : 0;
        var body = new byte[len];
        int got = 0;
        try
        {
            while (got < len)
            {
                int n = s.Read(body, got, len - got);
                if (n <= 0) break;
                got += n;
            }
        }
        catch (IOException)
        {
        }
        return new Response(status, headers, Encoding.ASCII.GetString(body, 0, got));
    }
}
