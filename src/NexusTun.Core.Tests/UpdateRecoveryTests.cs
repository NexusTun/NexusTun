using SQLite;

namespace NexusTun.Core.Tests;

public sealed partial class UpdateRecoveryTests
{
    private sealed class Installation : IDisposable
    {
        public string Root { get; }
        public string Work { get; }
        public string Config => Path.Combine(Root, "guiConfigs");
        public string Db => Path.Combine(Config, "guiNDB.db");
        public string Exe => Path.Combine(Root, "NexusTun.exe");
        public Dictionary<string, string> Plan { get; } = [];
        public UpdateTransaction Tx => new(Root, Work);

        public Installation(string? directory = null, string? workspace = null)
        {
            Root = directory ?? Directory.CreateTempSubdirectory("NexusTun-آزمایش-").FullName;
            Work = workspace ?? Path.Combine(Root, "work");
            Directory.CreateDirectory(Config);
            Directory.CreateDirectory(Path.Combine(Work, "payload"));
            File.WriteAllText(Exe, "old");
            var staged = Path.Combine(Work, "payload", "NexusTun.exe");
            File.WriteAllText(staged, "new");
            Plan.Add("NexusTun.exe", UpdateFiles.Hash(staged));
        }

        public void Dispose() => Directory.Delete(Root, true);
    }

    [Test]
    public async Task LockedJournalAfterCommitCannotRollBackSuccess()
    {
        using var install = new Installation();
        FileStream? held = null;
        try
        {
            install.Tx.Apply(install.Plan, () =>
            {
                held = File.OpenRead(install.Tx.Journal);
                return true;
            });
            await Assert.That(install.Tx.Committed).IsTrue();
            await Assert.That(install.Tx.Pending).IsFalse();
            await Assert.That(File.Exists(install.Tx.Journal)).IsTrue();
        }
        finally { held?.Dispose(); }
        install.Tx.Recover();
        await Assert.That(File.ReadAllText(install.Exe)).IsEqualTo("new");
    }

    [Test]
    public async Task FailedCommitStopsChildBeforeRestoringFiles()
    {
        using var install = new Installation();
        FileStream? child = null;
        try
        {
            await Assert.That(() => install.Tx.Apply(install.Plan, () =>
            {
                child = File.OpenRead(install.Exe);
                return false;
            }, () => child!.Dispose())).Throws<InvalidOperationException>();
            await Assert.That(File.ReadAllText(install.Exe)).IsEqualTo("old");
        }
        finally { child?.Dispose(); }
    }

    [Test]
    public async Task LostProfilesFailHealthAndRestoreDatabaseAndSettings()
    {
        using var install = new Installation();
        var options = Path.Combine(install.Config, "options.json");
        File.WriteAllText(options, "initial");
        using (var db = new SQLiteConnection(install.Db))
        {
            db.Execute("CREATE TABLE ProfileItem (IndexId TEXT PRIMARY KEY)");
            db.Execute("CREATE TABLE SubItem (Id TEXT PRIMARY KEY)");
            db.Execute("INSERT INTO ProfileItem VALUES ('profile')");
            db.Execute("INSERT INTO SubItem VALUES ('subscription')");
        }
        var original = UpdateFiles.Hash(install.Db);
        var check = new MigrationCheck(install.Root);
        check.Verify(install.Root);
        await Assert.That(() => install.Tx.Apply(install.Plan, () =>
        {
            using (var db = new SQLiteConnection(install.Db)) db.Execute("DELETE FROM ProfileItem");
            File.WriteAllText(options, "migrated");
            check.Verify(install.Root);
            return true;
        })).Throws<InvalidDataException>();
        check.Verify(install.Root);
        await Assert.That(UpdateFiles.Hash(install.Db)).IsEqualTo(original);
        await Assert.That(File.ReadAllText(options)).IsEqualTo("initial");
        await Assert.That(File.ReadAllText(Path.Combine(install.Work, "failed-config", "options.json"))).IsEqualTo("migrated");
    }

    [Test]
    public async Task InterruptedSettingsRestoreDoesNotMixWalFiles()
    {
        using var install = new Installation();
        File.WriteAllText(install.Db, "before");
        File.WriteAllText(install.Db + "-wal", "old wal");
        var snapshot = new UpdateSnapshot(install.Root, install.Work);
        var image = snapshot.Capture();
        File.WriteAllText(install.Db, "after");
        File.WriteAllText(install.Db + "-wal", "other wal");
        Directory.Move(install.Config, snapshot.Failed);
        new UpdateSnapshot(install.Root, install.Work).Restore(image);
        await Assert.That(File.ReadAllText(install.Db)).IsEqualTo("before");
        await Assert.That(File.ReadAllText(install.Db + "-wal")).IsEqualTo("old wal");
    }

    [Test]
    public async Task ActiveDatabaseWriterPreventsReplacement()
    {
        using var install = new Installation();
        using var writer = File.Create(install.Db);
        await Assert.That(() => install.Tx.Apply(install.Plan, () => true)).Throws<IOException>();
        await Assert.That(File.ReadAllText(install.Exe)).IsEqualTo("old");
    }

    [Test]
    public async Task ConcurrentInstallerCannotTakeLock()
    {
        using var install = new Installation();
        File.WriteAllBytes(Path.Combine(install.Root, ".nexustun-install.lock"), []);
        await Assert.That(UpdateCoordinator.IsInstalling(install.Root)).IsFalse();
        using (UpdateCoordinator.LockInstall(install.Root))
        {
            await Assert.That(UpdateCoordinator.IsInstalling(install.Root)).IsTrue();
            await Assert.That(() => UpdateCoordinator.LockInstall(install.Root)).Throws<IOException>();
        }
        using var second = UpdateCoordinator.LockInstall(install.Root);
    }

    [Test]
    public async Task RejectsInsufficientFreeSpaceBeforeWriting()
    {
        using var install = new Installation();
        await Assert.That(() => UpdateSpace.Require(install.Root, 100, UpdateSpace.Reserve + 99)).Throws<IOException>();
        UpdateSpace.Require(install.Root, 100, UpdateSpace.Reserve + 100);
    }

    [Test]
    public async Task TargetCanRetireOldGeoDuplicatesButMustMatchFingerprint()
    {
        var files = new Dictionary<string, string> { ["bin/xray/xray.exe"] = "A", ["bin/sing_box/sing-box.exe"] = "B" };
        var revision = UpdateFiles.BinFingerprint(files);
        await Assert.That(UpdateFiles.ValidPortable(files, revision)).IsTrue();
        files["bin/xray/xray.exe"] = "C";
        await Assert.That(UpdateFiles.ValidPortable(files, revision)).IsFalse();
        await Assert.That(UpdateFiles.ValidPortable(files, null)).IsFalse();
    }

    [Test]
    public async Task PublisherMetadataDoesNotConsumePortableChecksum()
    {
        var portable = new string('a', 64);
        var update = new string('b', 64);
        var body = $"Notes\r\nNexusTun-Bin-v1: {new string('c', 64)}\r\n{portable}  NexusTun-Portable-win-x64.zip\r\n{update}  NexusTun-Update-win-x64.zip";
        await Assert.That(NexusTunUpdateService.ExtractSha256FromReleaseBody(body, "NexusTun-Portable-win-x64.zip")).IsEqualTo(portable);
        await Assert.That(NexusTunUpdateService.ExtractSha256FromReleaseBody(body, "NexusTun-Update-win-x64.zip")).IsEqualTo(update);
        await Assert.That(NexusTunUpdateService.ExtractReadableReleaseNotes(body)).IsEqualTo("Notes");
    }

    [Test]
    public async Task MissingAssetRetriesFullButNetworkFailureIntegrityFailureAndCancelStop()
    {
        var portable = new UpdateCheckResult(true, "0.4.1", "0.5.0", "release", "full", ExpectedSha256: new string('a', 64));
        var small = portable with { IsSmallPackage = true, PortableFallback = portable };
        var chosen = await NexusTunSelfUpdater.WithPortableFallbackAsync(small,
            package => package.IsSmallPackage ? throw new HttpRequestException("missing", null, System.Net.HttpStatusCode.NotFound) : Task.FromResult(package), default);
        await Assert.That(chosen.IsSmallPackage).IsFalse();
        await Assert.That(async () => { await NexusTunSelfUpdater.WithPortableFallbackAsync(small,
            package => package.IsSmallPackage ? throw new HttpRequestException("offline") : Task.FromResult(package), default); })
            .Throws<HttpRequestException>();
        await Assert.That(async () => { await NexusTunSelfUpdater.WithPortableFallbackAsync(small,
            package => package.IsSmallPackage ? throw new OperationCanceledException() : Task.FromResult(package), default); })
            .Throws<OperationCanceledException>();
        int calls = 0;
        Task<bool> Invalid(UpdateCheckResult package) { calls++; throw new InvalidDataException("SHA-256"); }
        await Assert.That(async () => { await NexusTunSelfUpdater.WithPortableFallbackAsync(small, Invalid, default); })
            .Throws<InvalidDataException>();
        await Assert.That(async () => { await NexusTunSelfUpdater.WithPortableFallbackAsync(small, Invalid, new CancellationToken(true)); })
            .Throws<OperationCanceledException>();
        await Assert.That(calls).IsEqualTo(1);
    }

    [Test]
    public async Task HandshakeRejectsMismatchedServerProcess()
    {
        var id = Guid.NewGuid();
        using var server = UpdateChannel.Listen(id);
        await Assert.That(() => UpdateChannel.Connect(id, -1)).Throws<IOException>();
    }

    [Test]
    public async Task StableTagsMustMatchThreePartFileVersion()
    {
        await Assert.That(NexusTunUpdateService.IsNewerVersion("0.4.1", "0.5.0-beta")).IsFalse();
        await Assert.That(NexusTunUpdateService.IsNewerVersion("0.4.1", "0.5.0.0")).IsFalse();
        await Assert.That(NexusTunUpdateService.IsNewerVersion("0.4.1", "0.5.0")).IsTrue();
    }

    [Test]
    public async Task SingleDamagedPlanAndMissingProgressMarkersStillRestoreAllData()
    {
        foreach (var name in new[] { "pending.json", "plan.backup" })
        {
            using var install = new Installation();
            File.WriteAllText(install.Db, "original");
            Directory.CreateDirectory(Path.Combine(install.Config, "empty"));
            await Assert.That(() => install.Tx.Apply(install.Plan, () =>
            {
                File.WriteAllText(install.Db, "changed");
                Directory.Delete(Path.Combine(install.Config, "empty"));
                File.Delete(Path.Combine(install.Work, "awaiting-health"));
                File.Delete(Path.Combine(install.Work, "installing"));
                File.WriteAllText(Path.Combine(install.Work, name), "[]");
                return false;
            })).Throws<InvalidOperationException>();
            await Assert.That(install.Tx.Finished).IsTrue();
            await Assert.That(File.ReadAllText(install.Db)).IsEqualTo("original");
            await Assert.That(Directory.Exists(Path.Combine(install.Config, "empty"))).IsTrue();
            await Assert.That(File.ReadAllText(install.Exe)).IsEqualTo("old");
        }
    }

    [Test]
    public async Task LostOrEmptyPlansNeverAuthorizeCleanupEvenWithStagingMarker()
    {
        foreach (var damage in new[] { "", "[]", "{}", "{truncated" })
        {
            using var install = new Installation();
            File.WriteAllText(install.Db, "original");
            File.WriteAllText(Path.Combine(install.Work, "staging"), "true");
            await Assert.That(() => install.Tx.Apply(install.Plan, () =>
            {
                File.WriteAllText(install.Db, "changed");
                foreach (var name in new[] { "awaiting-health", "installing", "plan.backup", "pending.json" })
                    File.Delete(Path.Combine(install.Work, name));
                if (damage.Length > 0) File.WriteAllText(install.Tx.Journal, damage);
                return false;
            })).Throws<InvalidDataException>();
            await Assert.That(install.Tx.Pending).IsTrue();
            await Assert.That(install.Tx.CanClean).IsFalse();
            await Assert.That(() => install.Tx.Recover()).Throws<InvalidDataException>();
            await Assert.That(File.ReadAllText(Path.Combine(install.Work, "original-config", "guiNDB.db"))).IsEqualTo("original");
            await Assert.That(File.ReadAllText(Path.Combine(install.Work, "backup", "NexusTun.exe"))).IsEqualTo("old");
        }
    }

    [Test]
    public async Task MissingOrDamagedSnapshotStopsBeforeMovingLiveAndCanBeRetried()
    {
        foreach (var missing in new[] { true, false })
        {
            using var install = new Installation();
            File.WriteAllText(install.Db, "before");
            var snapshot = Path.Combine(install.Work, "original-config", "guiNDB.db");
            await Assert.That(() => install.Tx.Apply(install.Plan, () =>
            {
                File.WriteAllText(install.Db, "after");
                if (missing) File.Delete(snapshot);
                else File.WriteAllText(snapshot, "damaged");
                return false;
            })).Throws<IOException>();
            await Assert.That(install.Tx.CanClean).IsFalse();
            await Assert.That(File.ReadAllText(install.Db)).IsEqualTo("after");
            await Assert.That(Directory.Exists(Path.Combine(install.Work, "failed-config"))).IsFalse();
            File.WriteAllText(snapshot, "before");
            install.Tx.Recover();
            await Assert.That(File.ReadAllText(install.Db)).IsEqualTo("before");
            await Assert.That(install.Tx.Finished).IsTrue();
            await Assert.That(install.Tx.CanClean).IsFalse();
        }
    }

    [Test]
    public async Task MissingOrInvalidAclCannotDisplaceLiveSettings()
    {
        foreach (var missing in new[] { true, false })
        {
            using var install = new Installation();
            File.WriteAllText(install.Db, "before");
            var snapshot = new UpdateSnapshot(install.Root, install.Work);
            var image = snapshot.Capture();
            File.WriteAllText(install.Db, "after");
            if (missing) image.Access.Remove("guiNDB.db");
            else image.Access["guiNDB.db"] = "invalid";
            if (missing) await Assert.That(() => snapshot.Restore(image)).Throws<IOException>();
            else await Assert.That(() => snapshot.Restore(image)).Throws<ArgumentException>();
            await Assert.That(File.ReadAllText(install.Db)).IsEqualTo("after");
            await Assert.That(Directory.Exists(snapshot.Failed)).IsFalse();
        }
    }

    [Test]
    public async Task FailedVerificationKeepsBothGenerationsAndBlocksCleanup()
    {
        using var install = new Installation();
        File.WriteAllText(install.Db, "before");
        var tx = new UpdateTransaction(install.Root, install.Work, phase =>
        {
            if (phase == "config-restored") File.WriteAllText(install.Db, "independent");
        });
        await Assert.That(() => tx.Apply(install.Plan, () =>
        {
            File.WriteAllText(install.Db, "migrated");
            return false;
        })).Throws<AggregateException>();
        await Assert.That(() => install.Tx.Recover()).Throws<AggregateException>();
        await Assert.That(install.Tx.CanClean).IsFalse();
        await Assert.That(File.ReadAllText(install.Db)).IsEqualTo("independent");
        await Assert.That(File.ReadAllText(Path.Combine(install.Work, "failed-config", "guiNDB.db"))).IsEqualTo("migrated");
        await Assert.That(File.ReadAllText(Path.Combine(install.Work, "original-config", "guiNDB.db"))).IsEqualTo("before");
    }

    [Test]
    public async Task IndependentExecutableIsNeverOverwrittenOrDeclaredRestored()
    {
        using var install = new Installation();
        await Assert.That(() => install.Tx.Apply(install.Plan, () =>
        {
            File.WriteAllText(install.Exe, "unrelated");
            return false;
        })).Throws<AggregateException>();
        await Assert.That(install.Tx.Pending).IsTrue();
        await Assert.That(install.Tx.CanClean).IsFalse();
        await Assert.That(File.ReadAllText(install.Exe)).IsEqualTo("unrelated");
        File.Move(install.Exe, install.Exe + ".saved");
        install.Tx.Recover();
        await Assert.That(File.ReadAllText(install.Exe)).IsEqualTo("old");
    }

    [Test]
    public async Task MissingOriginalConfigQuarantinesNewGeneration()
    {
        using var install = new Installation();
        Directory.Delete(install.Config);
        await Assert.That(() => install.Tx.Apply(install.Plan, () =>
        {
            Directory.CreateDirectory(install.Config);
            File.WriteAllText(install.Db, "new");
            return false;
        })).Throws<InvalidOperationException>();
        await Assert.That(Directory.Exists(install.Config)).IsFalse();
        await Assert.That(File.ReadAllText(Path.Combine(install.Work, "failed-config", "guiNDB.db"))).IsEqualTo("new");
    }

    [Test]
    public async Task TamperedReceiptCannotAuthorizeCleanup()
    {
        using var install = new Installation();
        install.Tx.Apply(install.Plan, () => true);
        File.Copy(Path.Combine(install.Work, "committed"), Path.Combine(install.Work, "rolled-back"));
        await Assert.That(() => { _ = install.Tx.CanClean; }).Throws<InvalidDataException>();
        await Assert.That(() => install.Tx.Recover()).Throws<InvalidDataException>();
        await Assert.That(File.ReadAllText(install.Exe)).IsEqualTo("new");
        await Assert.That(File.ReadAllText(Path.Combine(install.Work, "backup", "NexusTun.exe"))).IsEqualTo("old");
    }

    [Test]
    public async Task SpaceIncludesCumulativeGrowthAndRecoveryCopies()
    {
        using var install = new Installation();
        File.WriteAllText(install.Db, "12345");
        foreach (var name in new[] { "bin/a", "bin/b" })
        {
            var path = Path.Combine(install.Work, "payload", name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "123456789");
            install.Plan.Add(name, UpdateFiles.Hash(path));
        }
        // 3 backup + 18 growth + 9 scratch + 3 rollback + 10 settings + 3 helper.
        var required = UpdateSpace.Reserve + 46;
        await Assert.That(() => UpdateSpace.BeforeInstall(install.Root, install.Work, install.Plan.Keys, true, required - 1)).Throws<IOException>();
        UpdateSpace.BeforeInstall(install.Root, install.Work, install.Plan.Keys, true, required);
    }

    [Test]
    public async Task UnknownTunWithoutIpv4BlocksUpdateButExistingAdaptersDoNot()
    {
        var tracker = new TunAdapterTracker(false, [("other", "singbox_tun")]);
        await Assert.That(tracker.AllDown([("OTHER", "singbox_tun"), ("lan", "Ethernet")])).IsTrue();
        await Assert.That(tracker.AllDown([("other", "singbox_tun"), ("ours", "xray_tun")])).IsFalse();
        await Assert.That(tracker.AllDown([("other", "singbox_tun"), ("ours", "renamed")])).IsFalse();
        await Assert.That(tracker.AllDown([("other", "singbox_tun")])).IsTrue();
    }

    [Test]
    public async Task UpdateWaitsForAlreadyActiveTunnelAndLateAdaptersEvenWithReusedIds()
    {
        foreach (var name in new[] { "xray_tun", "SINGBOX_TUN" })
        {
            var tracker = new TunAdapterTracker(true, [("fixed", name), ("lan", "Ethernet")]);
            await Assert.That(tracker.AllDown([("FIXED", name)])).IsFalse();
            await Assert.That(tracker.AllDown([("fixed", "renamed")])).IsFalse();
            await Assert.That(tracker.AllDown([("next", name)])).IsFalse();
            await Assert.That(tracker.AllDown([("lan", "Ethernet")])).IsTrue();
        }
    }


    private static void SeedDatabase(Installation install)
    {
        using var db = new SQLiteConnection(install.Db);
        db.Execute("CREATE TABLE ProfileItem(IndexId TEXT PRIMARY KEY, ConfigVersion INTEGER, ConfigType INTEGER, Address TEXT, Port INTEGER, Username TEXT, Password TEXT, PublicKey TEXT, ProtoExtra TEXT, TransportExtra TEXT, Id TEXT, Security TEXT)");
        db.Execute("INSERT INTO ProfileItem VALUES ('legacy',4,6,'example.test',443,'user','value','key','{}','{}','','')");
        db.Execute("CREATE TABLE SubItem(Id TEXT PRIMARY KEY, Url TEXT)");
        db.Execute("INSERT INTO SubItem VALUES ('subscription','https://example.test/fixture')");
        db.Execute("CREATE TABLE RoutingItem(Id TEXT PRIMARY KEY, IsActive INTEGER)");
        db.Execute("INSERT INTO RoutingItem VALUES ('custom',1)");
    }

    [Test]
    public async Task RetainedIdentifiersCannotHideLostConnectionData()
    {
        using var install = new Installation();
        SeedDatabase(install);
        var check = new MigrationCheck(install.Root);
        check.Verify(install.Root);
        foreach (var statement in new[]
        {
            "UPDATE ProfileItem SET Address=''", "UPDATE ProfileItem SET Port=0",
            "UPDATE ProfileItem SET Password=''", "UPDATE ProfileItem SET Username=NULL",
            "UPDATE ProfileItem SET PublicKey=''", "UPDATE ProfileItem SET ConfigType=4",
            "UPDATE ProfileItem SET ProtoExtra=NULL", "UPDATE ProfileItem SET TransportExtra=NULL",
            "UPDATE SubItem SET Url=''", "UPDATE RoutingItem SET IsActive=0"
        })
        {
            using var db = new SQLiteConnection(install.Db);
            db.Execute(statement);
            await Assert.That(() => check.Verify(install.Root)).Throws<InvalidDataException>();
            db.Execute("DROP TABLE ProfileItem");
            db.Execute("DROP TABLE SubItem");
            db.Execute("DROP TABLE RoutingItem");
            SeedDatabase(install);
        }
    }

    [Test]
    public async Task LegacyTuicCredentialMigrationAcceptsMovedFieldsButRejectsLoss()
    {
        using var install = new Installation();
        SeedDatabase(install);
        using var db = new SQLiteConnection(install.Db);
        db.Execute("UPDATE ProfileItem SET ConfigVersion=2, ConfigType=8, Username='', Password='', Id='account', Security='secret'");
        var check = new MigrationCheck(install.Root);
        db.Execute("UPDATE ProfileItem SET ConfigVersion=4, Username=Id, Password=Security");
        check.Verify(install.Root);
        db.Execute("UPDATE ProfileItem SET Password=''");
        await Assert.That(() => check.Verify(install.Root)).Throws<InvalidDataException>();
    }

    [Test]
    public async Task LegacyGamingConversionAcceptedButLostSettingsRejectHealth()
    {
        using var install = new Installation();
        SeedDatabase(install);
        var options = Path.Combine(install.Config, "nexustun_options.json");
        var config = Path.Combine(install.Config, "guiNConfig.json");
        new ConnectionOptions(Gaming: new GamingOptions(GamesOnly: true, Games: ["game.exe"]), Language: "fa").Write(options);
        File.WriteAllText(config, """{"Inbound":[{"LocalPort":12345}],"SimpleDNSItem":{"DirectDNS":"1.1.1.1"}}""");
        var check = new MigrationCheck(install.Root);
        ConnectionOptions.Read(options).Write(options);
        check.Verify(install.Root);
        var saved = File.ReadAllText(options);
        new ConnectionOptions().Write(options);
        await Assert.That(() => check.Verify(install.Root)).Throws<InvalidDataException>();
        File.Delete(options);
        await Assert.That(() => check.Verify(install.Root)).Throws<InvalidDataException>();
        File.WriteAllText(options, saved);
        File.WriteAllText(config, "{}");
        await Assert.That(() => check.Verify(install.Root)).Throws<InvalidDataException>();
        File.WriteAllText(config, "null");
        await Assert.That(() => { _ = new MigrationCheck(install.Root); }).Throws<InvalidDataException>();
    }

    [Test]
    public async Task ExistingCustomSettingsSurviveEvenWithoutSchemaMarker()
    {
        var config = new ServiceLib.Models.Configs.Config
        {
            Inbound = [new() { LocalPort = 23456, UdpEnabled = false, SniffingEnabled = false }],
            TunModeItem = new() { Stack = "system", Mtu = 9000, AutoRoute = false, StrictRoute = false, EnableIPv6Address = true },
            SimpleDNSItem = new() { DirectDNS = "1.1.1.1", RemoteDNS = "8.8.8.8", BootstrapDNS = "" },
            SpeedTestItem = new()
        };
        NexusTunBootstrap.ApplyDefaults(config, firstRun: false);
        await Assert.That(config.Inbound[0].LocalPort).IsEqualTo(23456);
        await Assert.That(config.Inbound[0].UdpEnabled).IsFalse();
        await Assert.That(config.Inbound[0].SniffingEnabled).IsFalse();
        await Assert.That(config.SimpleDNSItem.DirectDNS).IsEqualTo("1.1.1.1");
        await Assert.That(config.SimpleDNSItem.RemoteDNS).IsEqualTo("8.8.8.8");
        await Assert.That(config.SimpleDNSItem.BootstrapDNS).IsEqualTo(SmartDnsManager.DefaultBootstrapDns);
        await Assert.That(config.TunModeItem.Mtu).IsEqualTo(9000);
        await Assert.That(config.TunModeItem.StrictRoute).IsFalse();
        await Assert.That(config.TunModeItem.EnableIPv6Address).IsTrue();
        NexusTunBootstrap.ApplyDefaults(config, firstRun: true);
        await Assert.That(config.Inbound[0].LocalPort).IsEqualTo(NexusTunBootstrap.DefaultNexusTunLocalPort);
        await Assert.That(config.TunModeItem.StrictRoute).IsTrue();
    }

    [Test]
    public async Task FailedSaveCannotAdvanceSchemaOrHideMarkerError()
    {
        using var install = new Installation();
        var marker = Path.Combine(install.Config, "schema");
        File.WriteAllText(marker, "1");
        await Assert.That(async () => await NexusTunBootstrap.SaveMigrationAsync(() => Task.FromResult(-1), marker)).Throws<IOException>();
        await Assert.That(File.ReadAllText(marker)).IsEqualTo("1");
        using (var locked = File.OpenRead(marker))
            await Assert.That(async () => await NexusTunBootstrap.SaveMigrationAsync(() => Task.FromResult(0), marker)).Throws<IOException>();
        await Assert.That(File.ReadAllText(marker)).IsEqualTo("1");
        await NexusTunBootstrap.SaveMigrationAsync(() => Task.FromResult(0), marker);
        await Assert.That(File.ReadAllText(marker)).IsEqualTo(NexusTunBootstrap.CurrentConfigSchemaVersion.ToString());
    }


    [Test]
    public async Task CleanupRefusesInterruptedRollbackAndInvalidReceipt()
    {
        var work = NexusTunSelfUpdater.CreateWorkspace();
        var id = Path.GetFileName(work)[UpdateCoordinator.Prefix.Length..];
        try
        {
            using var install = new Installation(Path.Combine(work, "test-app"));
            var tx = new UpdateTransaction(install.Root, work);
            Directory.CreateDirectory(Path.Combine(work, "payload"));
            File.WriteAllText(Path.Combine(work, "payload", "NexusTun.exe"), "new");
            File.WriteAllText(install.Db, "before");
            var backup = Path.Combine(work, "backup", "NexusTun.exe");
            await Assert.That(() => tx.Apply(install.Plan, () =>
            {
                File.WriteAllText(install.Db, "after");
                File.WriteAllText(install.Exe, "unexpected");
                return false;
            })).Throws<AggregateException>();
            await UpdateCoordinator.CleanupAsync(id);
            await Assert.That(File.ReadAllText(backup)).IsEqualTo("old");
            await Assert.That(File.ReadAllText(Path.Combine(work, "original-config", "guiNDB.db"))).IsEqualTo("before");
            await Assert.That(File.ReadAllText(Path.Combine(work, "failed-config", "guiNDB.db"))).IsEqualTo("after");
            File.WriteAllText(Path.Combine(work, "rolled-back"), "true");
            await UpdateCoordinator.CleanupAsync(id);
            await Assert.That(File.ReadAllText(backup)).IsEqualTo("old");
            await Assert.That(File.Exists(tx.Journal)).IsTrue();
        }
        finally { if (Directory.Exists(work)) Directory.Delete(work, true); }
    }

    [Test]
    public async Task AlreadyCommittedPlanCannotBeReplayedAfterReceiptLoss()
    {
        using var install = new Installation();
        install.Tx.Apply(install.Plan, () => true);
        File.Delete(Path.Combine(install.Work, "plan.backup"));
        await Assert.That(install.Tx.Committed).IsTrue();
        File.Delete(Path.Combine(install.Work, "decision.json"));
        await Assert.That(install.Tx.Committed).IsTrue();
        File.Delete(Path.Combine(install.Work, "committed"));
        await Assert.That(() => install.Tx.Recover()).Throws<InvalidDataException>();
        await Assert.That(File.ReadAllText(install.Exe)).IsEqualTo("new");
    }

    [Test]
    public async Task LostChildControlPreventsRollbackUntilRecovery()
    {
        using var install = new Installation();
        File.WriteAllText(install.Db, "before");
        await Assert.That(() => install.Tx.Apply(install.Plan, () =>
        {
            File.WriteAllText(install.Db, "migrated");
            return false;
        }, () => throw new TimeoutException())).Throws<TimeoutException>();
        await Assert.That(install.Tx.CanClean).IsFalse();
        await Assert.That(File.ReadAllText(install.Db)).IsEqualTo("migrated");
        install.Tx.Recover();
        await Assert.That(File.ReadAllText(install.Db)).IsEqualTo("before");
        await Assert.That(install.Tx.Finished).IsTrue();
        await Assert.That(install.Tx.CanClean).IsFalse();
    }

    [Test]
    public async Task MovedRecoveryDirectoryCannotTargetAnotherInstallation()
    {
        using var install = new Installation();
        await Assert.That(() => install.Tx.Apply(install.Plan, () => false,
            () => throw new TimeoutException())).Throws<TimeoutException>();
        var other = Path.Combine(install.Root, "elsewhere", "work");
        Directory.CreateDirectory(Path.GetDirectoryName(other)!);
        Directory.Move(install.Work, other);
        await Assert.That(() => new UpdateTransaction(install.Root, other).Recover()).Throws<InvalidDataException>();
        await Assert.That(File.ReadAllText(install.Exe)).IsEqualTo("new");
    }

}
