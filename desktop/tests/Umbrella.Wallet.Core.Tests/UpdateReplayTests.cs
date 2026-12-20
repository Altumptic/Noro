using System.Net;
using Umbrella.Wallet.Infrastructure;
using Xunit;

namespace Umbrella.Wallet.Core.Tests;

/// <summary>
/// PHB-2026-13: a list the project really signed, served again under a newer tag. The signature holds, so
/// what has to refuse it is that the list does not name the newer version's file. The fixture is Beta 6's
/// published list and signature.
/// </summary>
public sealed class UpdateReplayTests
{
    private sealed class OldListUnderAnyTag : HttpMessageHandler
    {
        public List<string> Asked { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var name = request.RequestUri!.Segments[^1];
            Asked.Add(name);
            var fixture = name.EndsWith(".sig", StringComparison.Ordinal) ? "SHA256SUMS-Beta.txt.sig"
                : name.StartsWith("SHA256SUMS-", StringComparison.Ordinal) ? "SHA256SUMS-Beta.txt"
                : null;
            var response = fixture is null
                ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(File.ReadAllBytes(
                        Path.Combine(AppContext.BaseDirectory, "TestData", "release", fixture))),
                };
            response.RequestMessage = request;
            return Task.FromResult(response);
        }
    }

    [Theory]
    [InlineData("4.10.0-beta.10", InstallKind.Linux)]
    [InlineData("4.10.0-beta.10", InstallKind.WindowsInstaller)]
    [InlineData("4.10.0-beta.10", InstallKind.WindowsPortable)]
    [InlineData("4.10.0-beta.10", InstallKind.Android)]
    [InlineData("4.10.0", InstallKind.Linux)]
    public async Task An_old_signed_list_under_a_newer_tag_is_refused(string tagged, InstallKind kind)
    {
        Assert.True(UpdateService.TryParseVersion(tagged, out var version));
        var page = new OldListUnderAnyTag();
        var directory = Path.Combine(Path.GetTempPath(), $"replay-{Guid.NewGuid():N}");

        var (update, error) = await UpdateService.DownloadAsync(
            new ReleaseInfo(version, "v" + tagged, string.Empty, null, []), kind, directory,
            client: new HttpClient(page));

        Assert.Null(update);
        Assert.Contains("does not name", error, StringComparison.Ordinal);
        Assert.Equal(2, page.Asked.Count);          // the list and its signature; no program was fetched
        Assert.False(Directory.Exists(directory));
    }
}
