// Copyright (c) GooGuTeam. License under MIT License. See LICENSE in the project root for license information.

using System.Text;
using g0v0.Server.Common.Database.Models;
using g0v0.Server.Common.Database.Repository;
using g0v0.Server.Common.Fetching;
using g0v0.Server.Common.Utils;
using g0v0.Server.Stable.Routes;
using g0v0.Server.Stable.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using osu.Game.Beatmaps;
using Beatmap = g0v0.Server.Common.Database.Models.Beatmap;

namespace g0v0.Server.Stable.Tests.Routes;

[TestFixture]
public class BeatmapInfoRouteHandlerTests
{
    private const string Password = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

    private Mock<IUserRepository> _users = null!;
    private Mock<ILoginRepository> _logins = null!;
    private Mock<IBeatmapRepository> _beatmaps = null!;
    private Mock<IFetcher> _fetcher = null!;
    private Mock<IScoreRepository> _scores = null!;
    private StableWebAuthenticator _authenticator = null!;
    private ServiceProvider _services = null!;

    [SetUp]
    public void SetUp()
    {
        _users = new Mock<IUserRepository>();
        _logins = new Mock<ILoginRepository>();
        _beatmaps = new Mock<IBeatmapRepository>();
        _fetcher = new Mock<IFetcher>();
        _scores = new Mock<IScoreRepository>();
        _users.Setup(repository => repository.GetByUsernameAsync("player one")).ReturnsAsync(new User { Id = 1, Username = "player one" });
        _logins.Setup(repository => repository.GetPasswordHashAsync(1, It.IsAny<CancellationToken>())).ReturnsAsync(UserPasswordHasher.HashDigest(Password, workFactor: 4));
        _scores.Setup(repository => repository.GetByBeatmapIdAsync(It.IsAny<int>())).ReturnsAsync([]);
        _authenticator = new StableWebAuthenticator(_users.Object, _logins.Object);
        _services = new ServiceCollection().AddLogging().BuildServiceProvider();
    }

    [TearDown]
    public void TearDown()
    {
        _services.Dispose();
    }

    [Test]
    public async Task ResolvesByFilenameAndIgnoresClientIds()
    {
        const string filename = "Artist - Title (Mapper) [Normal].osu";
        _fetcher.Setup(fetcher => fetcher.FetchBeatmapByFilenameAsync(filename, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Beatmap
            {
                Id = 123,
                BeatmapSetId = 456,
                Checksum = "abc",
                Status = BeatmapOnlineStatus.Ranked,
            });
        _beatmaps.Setup(repository => repository.GetByIdAsync(999))
            .ReturnsAsync(new Beatmap
            {
                Id = 999,
                BeatmapSetId = 888,
                Checksum = "wrong",
                Status = BeatmapOnlineStatus.Ranked,
            });
        BeatmapInfoRouteHandler handler = new(_authenticator, _fetcher.Object, _scores.Object, NullLogger<BeatmapInfoRouteHandler>.Instance);

        string body = await ExecuteAsync(handler, CreateRequest($"{{\"Filenames\":[\"{filename}\"],\"Ids\":[999]}}"));

        Assert.That(body, Does.StartWith("0|123|456|abc|"));
        _beatmaps.Verify(repository => repository.GetByIdAsync(It.IsAny<int>()), Times.Never);
    }

    [Test]
    public async Task UnknownFilenameIsSkippedWithoutFallingBackToClientIds()
    {
        const string filename = "Unknown - Song (Mapper) [Normal].osu";
        _fetcher.Setup(fetcher => fetcher.FetchBeatmapByFilenameAsync(filename, It.IsAny<CancellationToken>()))
            .ReturnsAsync((Beatmap?)null);
        _beatmaps.Setup(repository => repository.GetByIdAsync(999))
            .ReturnsAsync(new Beatmap
            {
                Id = 999,
                BeatmapSetId = 888,
                Checksum = "wrong",
                Status = BeatmapOnlineStatus.Ranked,
            });
        BeatmapInfoRouteHandler handler = new(_authenticator, _fetcher.Object, _scores.Object, NullLogger<BeatmapInfoRouteHandler>.Instance);

        string body = await ExecuteAsync(handler, CreateRequest($"{{\"Filenames\":[\"{filename}\"],\"Ids\":[999]}}"));

        Assert.That(body, Is.Empty);
        _fetcher.Verify(fetcher => fetcher.FetchBeatmapByFilenameAsync(filename, It.IsAny<CancellationToken>()), Times.Once);
        _beatmaps.Verify(repository => repository.GetByIdAsync(It.IsAny<int>()), Times.Never);
    }

    private DefaultHttpContext CreateRequest(string body)
    {
        DefaultHttpContext context = new() { RequestServices = _services };
        context.Request.Method = "POST";
        context.Request.QueryString = new QueryString($"?u=player+one&h={Password}");
        context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body));
        context.Response.Body = new MemoryStream();
        return context;
    }

    private async Task<string> ExecuteAsync(BeatmapInfoRouteHandler handler, DefaultHttpContext context)
    {
        await (await handler.HandleAsync(context)).ExecuteAsync(context);
        return Encoding.UTF8.GetString(((MemoryStream)context.Response.Body).ToArray());
    }
}