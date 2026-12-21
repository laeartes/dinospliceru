using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;

using DinoSplicer.Api.Data;
using DinoSplicer.Api.Middleware;
using DinoSplicer.Api.Models;
using DinoSplicer.Api.Services;

using FluentAssertions;

using Microsoft.Extensions.DependencyInjection;

namespace DinoSplicer.Api.Tests.Controllers;

public class MultiUserConcurrencyTests(VideoApiFactory factory) : IClassFixture<VideoApiFactory>
{
    private static readonly TimeSpan JobTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);

    [Fact]
    public async Task ConcurrentSessions_UploadStreamCutCompressConvertChainAndSpliceInParallel_CompleteWithoutErrorsOrCrossSessionLeakage()
    {
        string samplePath = await SampleVideo.GetPathAsync();
        byte[] sampleBytes = await File.ReadAllBytesAsync(samplePath);
        sampleBytes.Length.Should().BeLessThanOrEqualTo((int)VideoApiFactory.TestMaxFileSizeBytes);

        const int userCount = 4;
        Guid[] sessions = Enumerable.Range(0, userCount).Select(_ => Guid.NewGuid()).ToArray();
        TaskCompletionSource startGate = new(TaskCreationOptions.RunContinuationsAsynchronously);

        Task<UserWorkflowResult>[] workflowTasks = sessions
            .Select((sessionId, index) => RunFullUserWorkflowAsync(sessionId, index, sampleBytes, startGate.Task))
            .ToArray();

        startGate.SetResult();
        UserWorkflowResult[] results = await Task.WhenAll(workflowTasks);

        // Verify strict per-session workspace isolation and cross-session 404 boundaries
        for (int i = 0; i < results.Length; i++)
        {
            UserWorkflowResult current = results[i];
            UserWorkflowResult other = results[(i + 1) % results.Length];

            using HttpClient currentClient = factory.CreateSessionClient(current.SessionId);

            List<VideoResponse>? workspaceVideos = await currentClient.GetFromJsonAsync<List<VideoResponse>>("/api/videos");
            workspaceVideos.Should().NotBeNull();
            workspaceVideos!.Select(v => v.Id).Should().BeEquivalentTo([current.UploadedVideoId, current.PromotedVideoId]);

            (await currentClient.GetAsync($"/api/videos/{other.UploadedVideoId}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
            (await currentClient.GetAsync($"/api/videos/{other.UploadedVideoId}/stream")).StatusCode.Should().Be(HttpStatusCode.NotFound);
            (await currentClient.GetAsync($"/api/cut-jobs/{other.CutJobId}/download")).StatusCode.Should().Be(HttpStatusCode.NotFound);
            (await currentClient.GetAsync($"/api/compression-jobs/{other.CompressionJobId}/download")).StatusCode.Should().Be(HttpStatusCode.NotFound);
            (await currentClient.GetAsync($"/api/splice-outputs/{other.FirstSpliceOutputId}/download")).StatusCode.Should().Be(HttpStatusCode.NotFound);
            (await currentClient.PostAsJsonAsync("/api/videos/from-job", new PromoteJobOutputRequest("cut", other.CutJobId)))
                .StatusCode.Should().Be(HttpStatusCode.NotFound);
            (await currentClient.DeleteAsync($"/api/videos/{other.UploadedVideoId}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        }
    }

    [Fact]
    public async Task ConcurrentAnonymousFirstRequests_ReceiveDistinctSessionCookiesAndIsolatedWorkspaces()
    {
        string fixturePath = Path.Combine(AppContext.BaseDirectory, "assets", "sample_320x240.mp4");
        byte[] sampleBytes = await File.ReadAllBytesAsync(fixturePath);
        const int anonymousUsers = 8;

        TaskCompletionSource startGate = new(TaskCreationOptions.RunContinuationsAsynchronously);

        Task<(Guid SessionId, Guid VideoId)>[] uploadTasks = Enumerable.Range(0, anonymousUsers).Select(_ => Task.Run(async () =>
        {
            using HttpClient client = factory.CreateAnonymousClient();
            await startGate.Task;

            using MultipartFormDataContent form = CreateUpload("anonymous.mp4", "video/mp4", sampleBytes);
            HttpResponseMessage response = await client.PostAsync("/api/videos", form);
            response.StatusCode.Should().Be(HttpStatusCode.Created);

            Guid sessionId = ExtractSessionIdFromSetCookie(response);
            VideoUploadResponse uploaded = (await response.Content.ReadFromJsonAsync<VideoUploadResponse>())!;
            return (sessionId, uploaded.Id);
        })).ToArray();

        startGate.SetResult();
        (Guid SessionId, Guid VideoId)[] results = await Task.WhenAll(uploadTasks);

        results.Select(r => r.SessionId).Should().OnlyHaveUniqueItems();
        results.Select(r => r.VideoId).Should().OnlyHaveUniqueItems();

        foreach ((Guid sessionId, Guid videoId) in results)
        {
            using HttpClient sessionClient = factory.CreateSessionClient(sessionId);
            List<VideoResponse>? videos = await sessionClient.GetFromJsonAsync<List<VideoResponse>>("/api/videos");
            videos.Should().NotBeNull();
            videos!.Select(v => v.Id).Should().Equal(videoId);
        }
    }

    [Fact]
    public async Task ConcurrentJobCreationPromotionStreamAndDelete_SameVideo_NeverReturns500()
    {
        Guid sessionId = Guid.NewGuid();
        (Guid videoId, Guid cutJobId) = await SeedReadyVideoWithReadyCutAsync(sessionId);

        TaskCompletionSource startGate = new(TaskCreationOptions.RunContinuationsAsynchronously);

        Task<HttpStatusCode>[] concurrentRequests =
        [
            RunAfterGateAsync(startGate.Task, async () =>
            {
                using HttpClient client = factory.CreateSessionClient(sessionId);
                HttpResponseMessage response = await client.PostAsJsonAsync(
                    $"/api/videos/{videoId}/cut",
                    new { startSeconds = 1.0, endSeconds = 4.0, mode = "FastCopy" }
                );
                return response.StatusCode;
            }),
            RunAfterGateAsync(startGate.Task, async () =>
            {
                using HttpClient client = factory.CreateSessionClient(sessionId);
                HttpResponseMessage response = await client.PostAsJsonAsync(
                    $"/api/videos/{videoId}/compress",
                    new { format = "Mp4", videoCodec = "H264", crf = 30, preset = "Ultrafast" }
                );
                return response.StatusCode;
            }),
            RunAfterGateAsync(startGate.Task, async () =>
            {
                using HttpClient client = factory.CreateSessionClient(sessionId);
                HttpResponseMessage response = await client.PostAsJsonAsync(
                    $"/api/videos/{videoId}/splice",
                    new { mode = "ByLength", value = 4 }
                );
                return response.StatusCode;
            }),
            RunAfterGateAsync(startGate.Task, async () =>
            {
                using HttpClient client = factory.CreateSessionClient(sessionId);
                HttpResponseMessage response = await client.PostAsJsonAsync(
                    "/api/videos/from-job",
                    new PromoteJobOutputRequest("cut", cutJobId)
                );
                return response.StatusCode;
            }),
            RunAfterGateAsync(startGate.Task, async () =>
            {
                using HttpClient client = factory.CreateSessionClient(sessionId);
                HttpResponseMessage response = await client.GetAsync($"/api/videos/{videoId}/stream");
                return response.StatusCode;
            }),
            RunAfterGateAsync(startGate.Task, async () =>
            {
                using HttpClient client = factory.CreateSessionClient(sessionId);
                HttpResponseMessage response = await client.DeleteAsync($"/api/videos/{videoId}");
                return response.StatusCode;
            }),
        ];

        startGate.SetResult();
        HttpStatusCode[] statusCodes = await Task.WhenAll(concurrentRequests);

        statusCodes.Should().NotContain(code => (int)code >= 500);
    }

    [Fact]
    public async Task CreateJobAndPromote_WhileVideoDeleteLockHeld_Return409VideoProcessing()
    {
        Guid sessionId = Guid.NewGuid();
        (Guid videoId, Guid cutJobId) = await SeedReadyVideoWithReadyCutAsync(sessionId);
        IVideoAccessCoordinator coordinator = factory.Services.GetRequiredService<IVideoAccessCoordinator>();

        coordinator.TryAcquireDelete(videoId).Should().BeTrue();
        try
        {
            using HttpClient client = factory.CreateSessionClient(sessionId);

            HttpResponseMessage cutRes = await client.PostAsJsonAsync(
                $"/api/videos/{videoId}/cut",
                new { startSeconds = 1.0, endSeconds = 4.0, mode = "FastCopy" }
            );
            HttpResponseMessage compressRes = await client.PostAsJsonAsync(
                $"/api/videos/{videoId}/compress",
                new { format = "Mp4", videoCodec = "H264", crf = 30, preset = "Ultrafast" }
            );
            HttpResponseMessage spliceRes = await client.PostAsJsonAsync(
                $"/api/videos/{videoId}/splice",
                new { mode = "ByLength", value = 4 }
            );
            HttpResponseMessage promoteRes = await client.PostAsJsonAsync(
                "/api/videos/from-job",
                new PromoteJobOutputRequest("cut", cutJobId)
            );

            await cutRes.ShouldBeApiErrorAsync(HttpStatusCode.Conflict, ApiErrorCodes.VideoProcessing);
            await compressRes.ShouldBeApiErrorAsync(HttpStatusCode.Conflict, ApiErrorCodes.VideoProcessing);
            await spliceRes.ShouldBeApiErrorAsync(HttpStatusCode.Conflict, ApiErrorCodes.VideoProcessing);
            await promoteRes.ShouldBeApiErrorAsync(HttpStatusCode.Conflict, ApiErrorCodes.VideoProcessing);
        }
        finally
        {
            coordinator.CompleteDelete(videoId);
        }
    }

    [Fact]
    public async Task ConcurrentStreamsAndDownloads_SameVideoAndJobOutput_AllReturnIdenticalBytesWithoutFileLocking()
    {
        Guid sessionId = Guid.NewGuid();
        (Guid videoId, Guid cutJobId) = await SeedReadyVideoWithReadyCutAsync(sessionId);

        string samplePath = await SampleVideo.GetPathAsync();
        byte[] expectedBytes = await File.ReadAllBytesAsync(samplePath);
        TaskCompletionSource startGate = new(TaskCreationOptions.RunContinuationsAsynchronously);

        Task[] streamTasks = Enumerable.Range(0, 12).Select(i => Task.Run(async () =>
        {
            using HttpClient client = factory.CreateSessionClient(sessionId);
            await startGate.Task;

            if (i % 2 == 0)
            {
                HttpResponseMessage response = await client.GetAsync($"/api/videos/{videoId}/stream");
                response.StatusCode.Should().Be(HttpStatusCode.OK);
                (await response.Content.ReadAsByteArrayAsync()).Should().Equal(expectedBytes);
            }
            else
            {
                using HttpRequestMessage request = new(HttpMethod.Get, $"/api/videos/{videoId}/stream");
                request.Headers.Range = new RangeHeaderValue(0, 1023);
                HttpResponseMessage response = await client.SendAsync(request);
                response.StatusCode.Should().Be(HttpStatusCode.PartialContent);
                (await response.Content.ReadAsByteArrayAsync()).Should().Equal(expectedBytes[..1024]);
            }
        })).ToArray();

        Task[] downloadTasks = Enumerable.Range(0, 12).Select(_ => Task.Run(async () =>
        {
            using HttpClient client = factory.CreateSessionClient(sessionId);
            await startGate.Task;

            HttpResponseMessage response = await client.GetAsync($"/api/cut-jobs/{cutJobId}/download");
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            (await response.Content.ReadAsByteArrayAsync()).Should().Equal(expectedBytes);
        })).ToArray();

        startGate.SetResult();
        await Task.WhenAll([.. streamTasks, .. downloadTasks]);
    }

    private async Task<UserWorkflowResult> RunFullUserWorkflowAsync(
        Guid sessionId,
        int userIndex,
        byte[] sampleBytes,
        Task startSignal
    )
    {
        using HttpClient client = factory.CreateSessionClient(sessionId);
        await startSignal;

        // 1. Upload with an identical original file name across all sessions to verify zero path collisions
        using MultipartFormDataContent uploadForm = CreateUpload("shared-name.mp4", "video/mp4", sampleBytes);
        HttpResponseMessage uploadResponse = await client.PostAsync("/api/videos", uploadForm);
        uploadResponse.StatusCode.Should().Be(HttpStatusCode.Created);
        VideoUploadResponse uploaded = (await uploadResponse.Content.ReadFromJsonAsync<VideoUploadResponse>())!;

        VideoResponse readyVideo = await PollVideoReadyAsync(client, uploaded.Id);
        readyVideo.DurationSeconds.Should().BeGreaterThan(5.0);

        // 2. Preview stream (full + HTTP byte-range)
        HttpResponseMessage streamResponse = await client.GetAsync($"/api/videos/{uploaded.Id}/stream");
        streamResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        (await streamResponse.Content.ReadAsByteArrayAsync()).Should().Equal(sampleBytes);

        using HttpRequestMessage rangeRequest = new(HttpMethod.Get, $"/api/videos/{uploaded.Id}/stream");
        rangeRequest.Headers.Range = new RangeHeaderValue(0, 511);
        HttpResponseMessage rangeResponse = await client.SendAsync(rangeRequest);
        rangeResponse.StatusCode.Should().Be(HttpStatusCode.PartialContent);
        (await rangeResponse.Content.ReadAsByteArrayAsync()).Should().Equal(sampleBytes[..512]);

        // 3. Submit Cut, Compress/Convert, and Splice in parallel for the same uploaded video
        string targetFormat = userIndex % 2 == 0 ? "Mkv" : "Mp4";
        Task<HttpResponseMessage> cutSubmitTask = client.PostAsJsonAsync(
            $"/api/videos/{uploaded.Id}/cut",
            new { startSeconds = 1.0, endSeconds = 5.0, mode = "FastCopy" }
        );
        Task<HttpResponseMessage> compressSubmitTask = client.PostAsJsonAsync(
            $"/api/videos/{uploaded.Id}/compress",
            new { format = targetFormat, videoCodec = "H264", crf = 30, preset = "Ultrafast" }
        );
        Task<HttpResponseMessage> spliceSubmitTask = client.PostAsJsonAsync(
            $"/api/videos/{uploaded.Id}/splice",
            new { mode = "ByLength", value = 4 }
        );

        await Task.WhenAll(cutSubmitTask, compressSubmitTask, spliceSubmitTask);

        HttpResponseMessage cutSubmit = await cutSubmitTask;
        HttpResponseMessage compressSubmit = await compressSubmitTask;
        HttpResponseMessage spliceSubmit = await spliceSubmitTask;

        cutSubmit.StatusCode.Should().Be(HttpStatusCode.Accepted);
        compressSubmit.StatusCode.Should().Be(HttpStatusCode.Accepted);
        spliceSubmit.StatusCode.Should().Be(HttpStatusCode.Accepted);

        CutJobResponse acceptedCut = (await cutSubmit.Content.ReadFromJsonAsync<CutJobResponse>())!;
        CompressionJobResponse acceptedCompress = (await compressSubmit.Content.ReadFromJsonAsync<CompressionJobResponse>())!;
        SpliceJobResponse acceptedSplice = (await spliceSubmit.Content.ReadFromJsonAsync<SpliceJobResponse>())!;

        // 4. Poll all three background jobs concurrently until Ready
        Task<CutJobResponse> cutPollTask = PollCutReadyAsync(client, acceptedCut.JobId);
        Task<CompressionJobResponse> compressPollTask = PollCompressionReadyAsync(client, acceptedCompress.JobId);
        Task<SpliceJobResponse> splicePollTask = PollSpliceReadyAsync(client, acceptedSplice.JobId);

        await Task.WhenAll(cutPollTask, compressPollTask, splicePollTask);

        CutJobResponse readyCut = await cutPollTask;
        CompressionJobResponse readyCompress = await compressPollTask;
        SpliceJobResponse readySplice = await splicePollTask;

        readyCut.OutputSizeBytes.Should().BeGreaterThan(0);
        readyCompress.OutputSizeBytes.Should().BeGreaterThan(0);
        readySplice.Outputs.Should().HaveCountGreaterThanOrEqualTo(2);

        // 5. Download outputs concurrently
        Guid firstSpliceOutputId = readySplice.Outputs[0].Id;
        Task<HttpResponseMessage> cutDownloadTask = client.GetAsync($"/api/cut-jobs/{readyCut.JobId}/download");
        Task<HttpResponseMessage> compressDownloadTask = client.GetAsync($"/api/compression-jobs/{readyCompress.JobId}/download");
        Task<HttpResponseMessage> spliceDownloadTask = client.GetAsync($"/api/splice-outputs/{firstSpliceOutputId}/download");

        await Task.WhenAll(cutDownloadTask, compressDownloadTask, spliceDownloadTask);

        HttpResponseMessage cutDownload = await cutDownloadTask;
        HttpResponseMessage compressDownload = await compressDownloadTask;
        HttpResponseMessage spliceDownload = await spliceDownloadTask;

        cutDownload.StatusCode.Should().Be(HttpStatusCode.OK);
        compressDownload.StatusCode.Should().Be(HttpStatusCode.OK);
        spliceDownload.StatusCode.Should().Be(HttpStatusCode.OK);
        (await cutDownload.Content.ReadAsByteArrayAsync()).Should().NotBeEmpty();
        (await compressDownload.Content.ReadAsByteArrayAsync()).Should().NotBeEmpty();
        (await spliceDownload.Content.ReadAsByteArrayAsync()).Should().NotBeEmpty();

        // 6. Tool chaining: promote the Cut output into a new video, stream it, and splice the chained video
        HttpResponseMessage promoteResponse = await client.PostAsJsonAsync(
            "/api/videos/from-job",
            new PromoteJobOutputRequest("cut", readyCut.JobId)
        );
        promoteResponse.StatusCode.Should().Be(HttpStatusCode.Created);
        VideoResponse promoted = (await promoteResponse.Content.ReadFromJsonAsync<VideoResponse>())!;
        promoted.Status.Should().Be(nameof(VideoStatus.Ready));

        HttpResponseMessage promotedStream = await client.GetAsync($"/api/videos/{promoted.Id}/stream");
        promotedStream.StatusCode.Should().Be(HttpStatusCode.OK);
        (await promotedStream.Content.ReadAsByteArrayAsync()).Should().NotBeEmpty();

        HttpResponseMessage chainedSpliceSubmit = await client.PostAsJsonAsync(
            $"/api/videos/{promoted.Id}/splice",
            new { mode = "ByLength", value = 2 }
        );
        chainedSpliceSubmit.StatusCode.Should().Be(HttpStatusCode.Accepted);
        SpliceJobResponse chainedAccepted = (await chainedSpliceSubmit.Content.ReadFromJsonAsync<SpliceJobResponse>())!;
        SpliceJobResponse chainedReady = await PollSpliceReadyAsync(client, chainedAccepted.JobId);
        chainedReady.Outputs.Should().NotBeEmpty();

        return new UserWorkflowResult(
            sessionId,
            uploaded.Id,
            promoted.Id,
            readyCut.JobId,
            readyCompress.JobId,
            firstSpliceOutputId
        );
    }

    private async Task<(Guid VideoId, Guid CutJobId)> SeedReadyVideoWithReadyCutAsync(Guid sessionId)
    {
        string samplePath = await SampleVideo.GetPathAsync();
        long sampleSize = new FileInfo(samplePath).Length;

        using IServiceScope scope = factory.Services.CreateScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        Video video = new()
        {
            SessionId = sessionId,
            OriginalFileName = "race.mp4",
            ContentType = "video/mp4",
            SizeBytes = sampleSize,
            DurationSeconds = SampleVideo.DurationSeconds,
            Resolution = new Resolution(320, 240),
            Codec = "h264",
            Status = VideoStatus.Ready,
            ExpiresAt = DateTime.UtcNow.Add(Video.RetentionPeriod),
        };
        video.FileName = $"{video.Id}.mp4";

        Guid cutJobId = Guid.NewGuid();
        string cutRelativePath = Path.Combine(CutJob.OutputDirectoryName, cutJobId.ToString(), "clip.mp4");
        CutJob cutJob = new()
        {
            Id = cutJobId,
            SourceVideoId = video.Id,
            StartSeconds = 1.0,
            EndSeconds = 5.0,
            Mode = CutMode.FastCopy,
            Status = CutJobStatus.Ready,
            OutputFileName = "race_cut.mp4",
            OutputStoragePath = cutRelativePath,
            OutputDurationSeconds = 4.0,
            OutputSizeBytes = sampleSize,
        };

        Directory.CreateDirectory(factory.StorageDirectory);
        File.Copy(samplePath, Path.Combine(factory.StorageDirectory, video.FileName), overwrite: true);

        string cutFullPath = Path.Combine(factory.StorageDirectory, cutRelativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(cutFullPath)!);
        File.Copy(samplePath, cutFullPath, overwrite: true);

        db.Videos.Add(video);
        db.CutJobs.Add(cutJob);
        await db.SaveChangesAsync();

        return (video.Id, cutJobId);
    }

    private static async Task<VideoResponse> PollVideoReadyAsync(HttpClient client, Guid videoId)
    {
        DateTime deadline = DateTime.UtcNow.Add(JobTimeout);
        while (DateTime.UtcNow < deadline)
        {
            HttpResponseMessage response = await client.GetAsync($"/api/videos/{videoId}");
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            VideoResponse video = (await response.Content.ReadFromJsonAsync<VideoResponse>())!;
            if (video.Status == nameof(VideoStatus.Ready))
            {
                return video;
            }

            video.Status.Should().NotBe(nameof(VideoStatus.Failed), $"video {videoId} failed metadata processing");
            await Task.Delay(PollInterval);
        }

        throw new TimeoutException($"Video {videoId} did not reach Ready within {JobTimeout}.");
    }

    private static async Task<CutJobResponse> PollCutReadyAsync(HttpClient client, Guid jobId)
    {
        DateTime deadline = DateTime.UtcNow.Add(JobTimeout);
        while (DateTime.UtcNow < deadline)
        {
            HttpResponseMessage response = await client.GetAsync($"/api/cut-jobs/{jobId}");
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            CutJobResponse job = (await response.Content.ReadFromJsonAsync<CutJobResponse>())!;
            if (job.Status == nameof(CutJobStatus.Ready))
            {
                return job;
            }

            job.Status.Should().NotBe(nameof(CutJobStatus.Failed), $"cut job {jobId} failed: {job.Error}");
            await Task.Delay(PollInterval);
        }

        throw new TimeoutException($"Cut job {jobId} did not reach Ready within {JobTimeout}.");
    }

    private static async Task<CompressionJobResponse> PollCompressionReadyAsync(HttpClient client, Guid jobId)
    {
        DateTime deadline = DateTime.UtcNow.Add(JobTimeout);
        while (DateTime.UtcNow < deadline)
        {
            HttpResponseMessage response = await client.GetAsync($"/api/compression-jobs/{jobId}");
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            CompressionJobResponse job = (await response.Content.ReadFromJsonAsync<CompressionJobResponse>())!;
            if (job.Status == nameof(CompressionJobStatus.Ready))
            {
                return job;
            }

            job.Status.Should().NotBe(nameof(CompressionJobStatus.Failed), $"compression job {jobId} failed: {job.Error}");
            await Task.Delay(PollInterval);
        }

        throw new TimeoutException($"Compression job {jobId} did not reach Ready within {JobTimeout}.");
    }

    private static async Task<SpliceJobResponse> PollSpliceReadyAsync(HttpClient client, Guid jobId)
    {
        DateTime deadline = DateTime.UtcNow.Add(JobTimeout);
        while (DateTime.UtcNow < deadline)
        {
            HttpResponseMessage response = await client.GetAsync($"/api/splice-jobs/{jobId}");
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            SpliceJobResponse job = (await response.Content.ReadFromJsonAsync<SpliceJobResponse>())!;
            if (job.Status == nameof(SpliceJobStatus.Ready))
            {
                return job;
            }

            job.Status.Should().NotBe(nameof(SpliceJobStatus.Failed), $"splice job {jobId} failed: {job.Error}");
            await Task.Delay(PollInterval);
        }

        throw new TimeoutException($"Splice job {jobId} did not reach Ready within {JobTimeout}.");
    }

    private static MultipartFormDataContent CreateUpload(string fileName, string contentType, byte[] bytes)
    {
        MultipartFormDataContent form = new();
        ByteArrayContent content = new(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        form.Add(content, "file", fileName);
        return form;
    }

    private static Guid ExtractSessionIdFromSetCookie(HttpResponseMessage response)
    {
        response.Headers.TryGetValues("Set-Cookie", out IEnumerable<string>? cookies).Should().BeTrue();
        string cookie = cookies!.Single(c => c.StartsWith($"{SessionCookieMiddleware.CookieName}=", StringComparison.Ordinal));
        string rawValue = cookie[(SessionCookieMiddleware.CookieName.Length + 1)..].Split(';')[0];
        Guid.TryParse(rawValue, out Guid parsed).Should().BeTrue();
        parsed.Should().NotBeEmpty();
        return parsed;
    }

    private static async Task<HttpStatusCode> RunAfterGateAsync(Task gate, Func<Task<HttpStatusCode>> action)
    {
        await gate;
        return await action();
    }

    private sealed record UserWorkflowResult(
        Guid SessionId,
        Guid UploadedVideoId,
        Guid PromotedVideoId,
        Guid CutJobId,
        Guid CompressionJobId,
        Guid FirstSpliceOutputId
    );
}
