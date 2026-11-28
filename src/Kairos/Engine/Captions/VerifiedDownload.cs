using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace Kairos.Engine.Captions;

/// <summary>A file fetched whole into a part file and checked (its size and SHA-256) before anything uses it.</summary>
static class VerifiedDownload
{
    /// <summary>
    /// Fetches <paramref name="source"/> (an https address, or a local file for testing) into <paramref name="part"/>, carrying
    /// on from what an earlier try left there; throws <see cref="IOException"/> when it is not exactly the expected file. A
    /// part cut short stays for the next try; a damaged one is deleted, so the next try starts again.
    /// </summary>
    /// <param name="name">What it is, for the error ("captions model").</param>
    public static async Task To(string part, string source, long bytes, string sha256, string name, IProgress<double>? progress,
        CancellationToken ct)
    {
        if (App.SideEffects.Held($"download {name}"))
            throw new IOException($"The {name} download was held (walk check).");
        await using (var output = new FileStream(part, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None, 1 << 20, useAsync: true))
        {
            long have = output.Length;
            if (have > bytes)
            {
                output.SetLength(0); // longer than the file: not a part of it
                have = 0;
            }
            output.Position = have;
            if (have < bytes)
            {
                if (Uri.TryCreate(source, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
                {
                    using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
                    using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                    if (have > 0)
                        request.Headers.Range = new RangeHeaderValue(have, null);
                    using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                    response.EnsureSuccessStatusCode();
                    if (response.StatusCode != HttpStatusCode.PartialContent || response.Content.Headers.ContentRange?.From != have)
                    {
                        // The whole file again (a server that does not carry on): written over from the start.
                        output.SetLength(0);
                        output.Position = have = 0;
                    }
                    await using var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                    await Copy(input, output, have, bytes, progress, ct).ConfigureAwait(false);
                }
                else
                {
                    await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, useAsync: true);
                    input.Position = have;
                    await Copy(input, output, have, bytes, progress, ct).ConfigureAwait(false);
                }
            }
        }
        long length = new FileInfo(part).Length;
        if (length < bytes)
            throw new IOException($"The {name} did not download completely.");
        bool whole = length == bytes;
        if (whole)
        {
            await using var check = new FileStream(part, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, useAsync: true);
            whole = Convert.ToHexStringLower(await SHA256.HashDataAsync(check, ct).ConfigureAwait(false)) == sha256;
        }
        if (!whole)
        {
            File.Delete(part);
            throw new IOException($"The downloaded {name} is damaged.");
        }
    }

    /// <summary>Clears a leftover; one still in use (a download running in this window) is cleared next time.</summary>
    public static void Quietly(Action delete)
    {
        try
        {
            delete();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    static readonly TimeSpan StallAfter = TimeSpan.FromMinutes(1);

    /// <param name="done">What the part already holds (the progress starts there).</param>
    static async Task Copy(Stream input, Stream output, long done, long bytes, IProgress<double>? progress, CancellationToken ct)
    {
        var buffer = new byte[1 << 20];
        int read, percent = -1;
        // A connection gone quiet (Wi-Fi dropped with no reset) ends the try after a minute with nothing: the part stays
        // for the next one, instead of a bar that never moves again
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
        while (true)
        {
            stall.CancelAfter(StallAfter);
            try
            {
                read = await input.ReadAsync(buffer, stall.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new IOException("The download stopped (no data for a minute).");
            }
            if (read <= 0)
                break;
            await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            done += read;
            if (done > bytes)
                break;
            int now = (int)(done * 100 / bytes);
            if (now != percent)
                progress?.Report((percent = now) / 100.0);
        }
    }
}
