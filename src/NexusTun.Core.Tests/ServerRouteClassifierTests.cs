using System.Net;
using ServiceLib.Models.Entities;

namespace NexusTun.Core.Tests;

public class ServerRouteClassifierTests
{
    [Test]
    public async Task IsDummyInfoNode_OnlyFiltersZeroAndInvalidAddresses()
    {
        await Assert.That(ServerRemarkParser.IsDummyInfoNode(new ProfileItem { Address = "0.0.0.0", Port = 443, Remarks = "Info" })).IsTrue();
        await Assert.That(ServerRemarkParser.IsDummyInfoNode(new ProfileItem { Address = "::", Port = 443, Remarks = "Info" })).IsTrue();
        await Assert.That(ServerRemarkParser.IsDummyInfoNode(new ProfileItem { Address = "", Port = 443, Remarks = "Empty" })).IsTrue();
        await Assert.That(ServerRemarkParser.IsDummyInfoNode(new ProfileItem { Address = "51.254.221.65", Port = 0, Remarks = "ZeroPort" })).IsTrue();

        // Nodes with a real IP (even with quota/info remarks) must NOT be removed
        await Assert.That(ServerRemarkParser.IsDummyInfoNode(new ProfileItem { Address = "1.1.1.1", Port = 443, Remarks = "⏳ 0.419/50GB 🗓" })).IsFalse();
        await Assert.That(ServerRemarkParser.IsDummyInfoNode(new ProfileItem { Address = "51.254.221.65", Port = 443, Remarks = "📊 حجم: 10GB" })).IsFalse();
    }

    [Test]
    public async Task Parse_DoesNotConfuseEnglishWordsWithCountryCodes()
    {
        await Assert.That(ServerRemarkParser.Parse("In the Last Hope").CountryCode).IsEqualTo("UN");
        await Assert.That(ServerRemarkParser.Parse("The Lucky Few").CountryCode).IsEqualTo("UN");
        await Assert.That(ServerRemarkParser.Parse("This is my server").CountryCode).IsEqualTo("UN");
        await Assert.That(ServerRemarkParser.Parse("VIP-US2").CountryCode).IsEqualTo("US");
        await Assert.That(ServerRemarkParser.Parse("IN1 Mumbai").CountryCode).IsEqualTo("IN");
        await Assert.That(ServerRemarkParser.Parse("DE-01 Frankfurt").CountryCode).IsEqualTo("DE");
    }

    [Test]
    public async Task ClassifyIpFromBundledGeoIp_DetectsIranCdnAndDirect()
    {
        var geoIpPath = FindBundledGeoIp();
        if (geoIpPath is null) return;

        await Assert.That(ServerRouteClassifier.ClassifyIpFromFile(geoIpPath, IPAddress.Parse("178.22.122.100"))).IsEqualTo(ServerRouteKind.Tunnel);
        await Assert.That(ServerRouteClassifier.ClassifyIpFromFile(geoIpPath, IPAddress.Parse("104.16.132.229"))).IsEqualTo(ServerRouteKind.Cloudflare);
        await Assert.That(ServerRouteClassifier.ClassifyIpFromFile(geoIpPath, IPAddress.Parse("151.101.1.69"))).IsEqualTo(ServerRouteKind.Fastly);
        await Assert.That(ServerRouteClassifier.ClassifyIpFromFile(geoIpPath, IPAddress.Parse("13.32.0.1"))).IsEqualTo(ServerRouteKind.CloudFront);
        await Assert.That(ServerRouteClassifier.ClassifyIpFromFile(geoIpPath, IPAddress.Parse("51.254.221.65"))).IsEqualTo(ServerRouteKind.Direct);
        await Assert.That(ServerRouteClassifier.ClassifyIpFromFile(geoIpPath, IPAddress.Parse("10.10.34.35"))).IsEqualTo(ServerRouteKind.Unknown);
        await Assert.That(ServerRouteClassifier.ClassifyIpFromFile(geoIpPath, IPAddress.Parse("127.0.0.1"))).IsEqualTo(ServerRouteKind.Unknown);
    }

    private static string? FindBundledGeoIp()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "src", "NexusTun.Desktop", "bin_assets", "geoip.dat");
            if (File.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }
        return null;
    }
}
