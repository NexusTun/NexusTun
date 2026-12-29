using ServiceLib.Models.Configs;
using SQLite;

namespace NexusTun.Core.Tests;

public sealed partial class UpdateRecoveryTests
{
    [Test]
    public async Task LostPolicyCredentialsAndSidecarsBlockMigrationAndRollbackApproval()
    {
        foreach (var change in new[] { "UPDATE ProfileItem SET ShortId=''", "UPDATE RoutingItem SET RuleSet='[]'",
                     "UPDATE SubItem SET RequestHeaders=NULL", "nexustun_sub_meta.json", "custom/data.tmp" })
        {
            using var install = new Installation();
            SeedDatabase(install);
            using (var db = new SQLiteConnection(install.Db))
            {
                db.Execute("ALTER TABLE ProfileItem ADD COLUMN ShortId TEXT DEFAULT 'abcd'");
                db.Execute("ALTER TABLE RoutingItem ADD COLUMN RuleSet TEXT DEFAULT '[{}]'");
                db.Execute("ALTER TABLE SubItem ADD COLUMN RequestHeaders TEXT DEFAULT 'fixture'");
            }
            Directory.CreateDirectory(Path.Combine(install.Config, "custom"));
            foreach (var name in new[] { "nexustun_sub_meta.json", "custom/data.tmp" })
                File.WriteAllText(Path.Combine(install.Config, name), "{}");
            var check = new MigrationCheck(install.Root);
            await Assert.That(() => install.Tx.Apply(install.Plan, () => false)).Throws<InvalidOperationException>();
            MigrationCheck.VerifyRollback(install.Root, install.Work);
            if (change.StartsWith("UPDATE"))
            {
                using var db = new SQLiteConnection(install.Db);
                db.Execute(change);
            }
            else File.Delete(Path.Combine(install.Config, change));
            await Assert.That(() => check.Verify(install.Root)).Throws<InvalidDataException>();
            await Assert.That(() => install.Tx.VerifyRestoredStartup(MigrationCheck.VerifyRollback, DateTimeOffset.UtcNow))
                .Throws<InvalidDataException>();
            await Assert.That(install.Tx.CanClean).IsFalse();
        }
    }

    [Test]
    public async Task RelocationRecognizesOnlyTerminalSessionsWithoutGrantingRecoveryRights()
    {
        foreach (var state in new[] { "committed", "approved", "unverified", "damaged" })
        {
            using var install = new Installation();
            if (state == "committed") install.Tx.Apply(install.Plan, () => true);
            else
            {
                await RollBack(install);
                if (state != "unverified")
                    install.Tx.VerifyRestoredStartup(MigrationCheck.VerifyRollback, DateTimeOffset.UtcNow);
            }
            await Assert.That(new UpdateLedger(install.Work).RelocatedCompleted()).IsFalse();
            var moved = Path.Combine(install.Root, "new-location", "work");
            Directory.CreateDirectory(Path.GetDirectoryName(moved)!);
            Directory.Move(install.Work, moved);
            var ledger = new UpdateLedger(moved);
            if (state == "damaged")
            {
                File.WriteAllText(Path.Combine(moved, "startup-verified.json"), "{}");
                await Assert.That(() => { _ = ledger.RelocatedCompleted(); }).Throws<InvalidDataException>();
            }
            else await Assert.That(ledger.RelocatedCompleted()).IsEqualTo(state is "committed" or "approved");
            await Assert.That(() => { _ = ledger.Read(); }).Throws<InvalidDataException>();
            await Assert.That(Directory.Exists(Path.Combine(moved, "backup"))).IsTrue();
        }
    }

    [Test]
    public async Task ReconnectCannotDowngradeProtectionOrExposeApplicationPaths()
    {
        using var install = new Installation();
        var split = new SplitTunnelOptions(true, SplitTunnelMode.Include,
            [new(SplitTunnelMatchKind.ExactPath, @"C:\private\game.exe", "game"),
             new(SplitTunnelMatchKind.ProcessName, "app.exe", "app")]);
        var kill = new UpdateReconnect("a", true, false, true);
        kill.Save(install.Work);
        await Assert.That(UpdateReconnect.Take(install.Work, true) == kill).IsTrue();
        await Assert.That(ConnectionProtection.Matches(kill, "a", true, false, true, null)).IsTrue();
        await Assert.That(ConnectionProtection.Matches(kill, "a", true, false, false, null)).IsFalse();
        await Assert.That(ConnectionProtection.Matches(kill, "a", true, false, true, split)).IsFalse();
        await Assert.That(ConnectionProtection.Matches(kill, "a", false, false, true, null)).IsFalse();
        foreach (var gaming in new[] { true, false })
        {
            var request = new UpdateReconnect("a", true, gaming, false, ConnectionProtection.Policy(split));
            request.Save(install.Work);
            var path = Path.Combine(install.Work, "reconnect.json");
            var saved = File.ReadAllText(path);
            await Assert.That(saved.Contains("private")).IsFalse();
            await Assert.That(UpdateReconnect.Take(install.Work, true) == request).IsTrue();
            foreach (var damaged in new[] { saved.Replace("KillSwitch", "lost"), saved.Replace("SplitPolicy", "lost"),
                         saved.Replace(request.SplitPolicy, "") })
            {
                File.WriteAllText(path, damaged);
                await Assert.That(UpdateReconnect.Take(install.Work, true) == null).IsTrue();
            }
            bool Matches(SplitTunnelOptions? opt) => ConnectionProtection.Matches(request, "a", true, gaming, false, opt);
            await Assert.That(Matches(split with { Apps = split.Entries.Reverse().ToArray() })).IsTrue();
            await Assert.That(Matches(split with { Mode = SplitTunnelMode.Exclude })).IsFalse();
            await Assert.That(Matches(split with { Apps = [split.Entries[0]] })).IsFalse();
            await Assert.That(Matches(null)).IsFalse();
        }
    }

    [Test]
    public async Task ArchiveRequiresIntactExpiredApprovalAndKeepsOriginalData()
    {
        foreach (var state in new[] { "recent", "damaged", "expired" })
        {
            var work = NexusTunSelfUpdater.CreateWorkspace();
            var id = Path.GetFileName(work)[UpdateCoordinator.Prefix.Length..];
            var archive = Path.Combine(AppContext.BaseDirectory, ".nexustun-archive-" + id);
            using var install = new Installation(Path.Combine(AppContext.BaseDirectory, "test-" + id), work);
            try
            {
                await RollBack(install);
                install.Tx.VerifyRestoredStartup(MigrationCheck.VerifyRollback,
                    DateTimeOffset.UtcNow.AddDays(state == "recent" ? 0 : -2));
                var ledger = new UpdateLedger(work);
                var backup = new UpdateCoordinator.BackupInfo(id, ledger.ApprovedAt()!.Value, 0, ledger.Read().Hash);
                var original = Path.Combine(work, "original-config", "guiNDB.db");
                var hash = UpdateFiles.Hash(original);
                if (state == "damaged") File.WriteAllText(original, "broken");
                if (state != "expired")
                {
                    await Assert.That(() => UpdateCoordinator.ArchiveRollback(backup)).Throws<Exception>();
                    await Assert.That(File.Exists(Path.Combine(work, "backup", "NexusTun.exe"))).IsTrue();
                    continue;
                }
                using (var db = new SQLiteConnection(install.Db)) db.Execute("UPDATE SubItem SET Url='edited'");
                UpdateCoordinator.ArchiveRollback(backup);
                await Assert.That(Directory.Exists(work)).IsFalse();
                await Assert.That(Directory.Exists(Path.Combine(archive, "backup"))).IsFalse();
                await Assert.That(UpdateFiles.Hash(Path.Combine(archive, "original-config", "guiNDB.db"))).IsEqualTo(hash);
            }
            finally
            {
                if (Directory.Exists(work)) Directory.Delete(work, true);
                if (Directory.Exists(archive)) Directory.Delete(archive, true);
            }
        }
    }

    [Test]
    public async Task LegacySettingsMayMoveButNestedUserPreferencesCannotDisappear()
    {
        using var install = new Installation();
        SeedDatabase(install);
        var config = Path.Combine(install.Config, "guiNConfig.json");
        File.WriteAllText(config, """{"ConstItem":{"GeoSourceUrl":"source"},"GuiItem":{"AutoUpdateInterval":17},"Inbound":[{"LocalPort":12345,"AllowLANConn":true}],"Custom":{"Rules":["a","b"]}}""");
        var check = new MigrationCheck(install.Root);
        const string migrated = """{"RoutingBasicItem":{"GeoSourceUrl":"source","AutoUpdateInterval":17},"GuiItem":{"AutoUpdateInterval":0},"Inbound":[{"LocalPort":12345,"AllowLANConn":true}],"Custom":{"Rules":["a","b"]}}""";
        File.WriteAllText(config, migrated);
        check.Verify(install.Root);
        foreach (var loss in new[] { migrated.Replace("source", "changed"), migrated.Replace("true", "false"),
                     migrated.Replace("17", "0"), migrated.Replace("\"b\"", "\"lost\"") })
        {
            File.WriteAllText(config, loss);
            await Assert.That(() => check.Verify(install.Root)).Throws<InvalidDataException>();
        }
    }

    [Test]
    public async Task LegacyRoutingSplitAndTransportUpgradeMustPreserveEffectiveValues()
    {
        using var install = new Installation();
        SeedDatabase(install);
        using var db = new SQLiteConnection(install.Db);
        db.Execute("ALTER TABLE RoutingItem ADD COLUMN RuleSet TEXT");
        db.Execute("ALTER TABLE RoutingItem ADD COLUMN RuleVersion INTEGER DEFAULT 0");
        db.Execute("""UPDATE RoutingItem SET RuleSet='[{"Domain":["a"],"Ip":["b"],"OutboundTag":"direct"}]'""");
        db.Execute("ALTER TABLE ProfileItem ADD COLUMN Network TEXT");
        db.Execute("ALTER TABLE ProfileItem ADD COLUMN Path TEXT");
        db.Execute("UPDATE ProfileItem SET ConfigVersion=3,Network='ws',Path='/endpoint'");
        var check = new MigrationCheck(install.Root);
        db.Execute("""UPDATE RoutingItem SET RuleVersion=1,RuleSet='[{"Id":"first","Domain":["a"],"OutboundTag":"direct"},{"Id":"second","Ip":["b"],"OutboundTag":"direct"}]'""");
        db.Execute("""UPDATE ProfileItem SET ConfigVersion=4,TransportExtra='{"Path":"/endpoint"}'""");
        check.Verify(install.Root);
        db.Execute("UPDATE RoutingItem SET RuleSet=replace(RuleSet,'direct','proxy')");
        await Assert.That(() => check.Verify(install.Root)).Throws<InvalidDataException>();
        db.Execute("UPDATE RoutingItem SET RuleSet=replace(RuleSet,'proxy','direct')");
        db.Execute("UPDATE ProfileItem SET TransportExtra='{}'");
        await Assert.That(() => check.Verify(install.Root)).Throws<InvalidDataException>();
    }

    [Test]
    public async Task LegacyVlessEncryptionMustReachTheNewProtocolFields()
    {
        using var install = new Installation();
        SeedDatabase(install);
        using var db = new SQLiteConnection(install.Db);
        db.Execute("UPDATE ProfileItem SET ConfigType=5,ConfigVersion=2,Id='credential',Security='none',Username='',Password=''");
        var check = new MigrationCheck(install.Root);
        db.Execute("UPDATE ProfileItem SET ConfigVersion=4,Password=Id");
        await Assert.That(() => check.Verify(install.Root)).Throws<InvalidDataException>();
        db.Execute("""UPDATE ProfileItem SET ProtoExtra='{"VlessEncryption":"none"}'""");
        check.Verify(install.Root);
    }

    private static async Task RollBack(Installation install)
    {
        SeedDatabase(install);
        new ConnectionOptions(Language: "fa").Write(Path.Combine(install.Config, "nexustun_options.json"));
        File.WriteAllText(Path.Combine(install.Config, "guiNConfig.json"), """{"Inbound":[{"LocalPort":12345}]}""");
        await Assert.That(() => install.Tx.Apply(install.Plan, () => false)).Throws<InvalidOperationException>();
    }

    [Test]
    public async Task ValidButEmptyOrAlteredDatabaseAfterRollbackCannotApproveCleanup()
    {
        foreach (var statement in new[] { "DELETE FROM ProfileItem", "DELETE FROM SubItem",
                     "UPDATE ProfileItem SET Password=''", "UPDATE SubItem SET Url=''", "UPDATE RoutingItem SET IsActive=0" })
        {
            using var install = new Installation();
            await RollBack(install);
            var original = UpdateFiles.Hash(install.Db);
            using (var db = new SQLiteConnection(install.Db))
            {
                db.Execute(statement);
                await Assert.That(db.ExecuteScalar<string>("PRAGMA quick_check")).IsEqualTo("ok");
            }
            await Assert.That(() => install.Tx.VerifyRestoredStartup(MigrationCheck.VerifyRollback, DateTimeOffset.UtcNow))
                .Throws<InvalidDataException>();
            await Assert.That(new UpdateLedger(install.Work).ApprovedAt() == null).IsTrue();
            await Assert.That(UpdateFiles.Hash(Path.Combine(install.Work, "original-config", "guiNDB.db"))).IsEqualTo(original);
            await Assert.That(File.ReadAllText(Path.Combine(install.Work, "backup", "NexusTun.exe"))).IsEqualTo("old");
        }
    }

    [Test]
    public async Task LostSettingsOrChangedBinaryPreventApproval()
    {
        foreach (var name in new[] { "guiNConfig.json", "nexustun_options.json", "NexusTun.exe" })
        {
            using var install = new Installation();
            await RollBack(install);
            var path = name == "NexusTun.exe" ? install.Exe : Path.Combine(install.Config, name);
            File.Delete(path);
            if (name == "NexusTun.exe")
                await Assert.That(() => install.Tx.VerifyRestoredStartup(MigrationCheck.VerifyRollback, DateTimeOffset.UtcNow)).Throws<IOException>();
            else
                await Assert.That(() => install.Tx.VerifyRestoredStartup(MigrationCheck.VerifyRollback, DateTimeOffset.UtcNow)).Throws<InvalidDataException>();
            await Assert.That(new UpdateLedger(install.Work).ApprovedAt() == null).IsTrue();
        }
    }

    [Test]
    public async Task RetentionStartsAfterDataVerificationAndRejectsAlteredReceipt()
    {
        using var install = new Installation();
        await RollBack(install);
        var now = DateTimeOffset.FromUnixTimeSeconds(1800000000);
        var ledger = new UpdateLedger(install.Work);
        await Assert.That(ledger.RetentionExpired(now.AddDays(10))).IsFalse();
        install.Tx.VerifyRestoredStartup(MigrationCheck.VerifyRollback, now);
        await Assert.That(ledger.RetentionExpired(now.AddHours(23))).IsFalse();
        await Assert.That(ledger.RetentionExpired(now.AddHours(24))).IsTrue();
        var approval = Path.Combine(install.Work, "startup-verified.json");
        File.WriteAllText(approval, File.ReadAllText(approval).Replace("1800000000", "1000000000"));
        await Assert.That(() => { _ = ledger.RetentionExpired(now); }).Throws<InvalidDataException>();
    }

    [Test]
    public async Task ReconnectSettingsNeverMutatePermanentConfig()
    {
        var config = new Config
        {
            IndexId = "saved",
            SimpleDNSItem = new() { DirectDNS = "custom", RemoteDNS = "remote", BootstrapDNS = "bootstrap" },
            TunModeItem = new() { Mtu = 1410, StrictRoute = false, Stack = "system" }
        };
        var runtime = NexusTunConnectionService.RuntimeConfig(config, true);
        runtime.IndexId = "other";
        new SmartDnsManager().ApplyCoreAntiCensorshipDns(runtime);
        TunAutoPilot.ApplyProfileToConfig(runtime, new("test", "test", true, "gvisor", 1300, true, true, false));
        await Assert.That(config.IndexId).IsEqualTo("saved");
        await Assert.That(config.SimpleDNSItem.DirectDNS).IsEqualTo("custom");
        await Assert.That(config.SimpleDNSItem.RemoteDNS).IsEqualTo("remote");
        await Assert.That(config.SimpleDNSItem.BootstrapDNS).IsEqualTo("bootstrap");
        await Assert.That(config.TunModeItem.Mtu).IsEqualTo(1410);
        await Assert.That(config.TunModeItem.StrictRoute).IsFalse();
        await Assert.That(config.TunModeItem.Stack).IsEqualTo("system");
    }

    [Test]
    public async Task ReconnectRequiresCompleteOriginalSessionAndExactMode()
    {
        using var install = new Installation();
        var path = Path.Combine(install.Work, "reconnect.json");
        var request = new UpdateReconnect("active", true, true);
        request.Save(install.Work);
        var saved = File.ReadAllText(path);
        foreach (var damaged in new[] { """{"ProfileId":"active"}""", saved.Replace("Gaming", "Proxy"),
                     saved.Replace("active", "other"), saved.Replace("Mode", "Missing"), saved.Replace("Digest", "Extra") })
        {
            File.WriteAllText(path, damaged);
            await Assert.That(UpdateReconnect.Take(install.Work, true) == null).IsTrue();
        }
        File.WriteAllText(Path.Combine(install.Root, "reconnect.json"), saved);
        await Assert.That(UpdateReconnect.Take(install.Root, true) == null).IsTrue();
    }

    [Test]
    public async Task ResumeSpaceAccountsForCacheAndOutputOnBothDrives()
    {
        long free = UpdateSpace.Reserve;
        await Assert.That(() => UpdateSpace.BeforeDownload(@"C:\cache", @"C:\file", 100, free + 199)).Throws<IOException>();
        UpdateSpace.BeforeDownload(@"C:\cache", @"C:\file", 100, free + 200);
        await Assert.That(() => UpdateSpace.BeforeDownload(@"C:\cache", @"D:\file", 100, free + 99, free + 100)).Throws<IOException>();
        await Assert.That(() => UpdateSpace.BeforeDownload(@"C:\cache", @"D:\file", 100, free + 100, free + 99)).Throws<IOException>();
        UpdateSpace.BeforeDownload(@"C:\cache", @"D:\file", 100, free + 100, free + 100);
    }

    [Test]
    public async Task ExpiredBackupIsDeletedOnlyAfterFreshVerification()
    {
        var work = NexusTunSelfUpdater.CreateWorkspace();
        var id = Path.GetFileName(work)[UpdateCoordinator.Prefix.Length..];
        using var install = new Installation(Path.Combine(AppContext.BaseDirectory, "test-" + id), work);
        try
        {
            await RollBack(install);
            install.Tx.VerifyRestoredStartup(MigrationCheck.VerifyRollback, DateTimeOffset.UtcNow.AddDays(-2));
            var backup = Path.Combine(work, "original-config", "guiNDB.db");
            void Verify(string _, string stage) => MigrationCheck.VerifyRollback(install.Root, stage);
            using (var db = new SQLiteConnection(install.Db))
            {
                db.Execute("DELETE FROM ProfileItem");
                db.Execute("DELETE FROM SubItem");
            }
            await UpdateCoordinator.CleanupAsync(id, Verify);
            await Assert.That(File.Exists(backup)).IsTrue();
            File.Copy(backup, install.Db, true);
            await UpdateCoordinator.CleanupAsync(id, Verify);
            await Assert.That(Directory.Exists(work)).IsFalse();
        }
        finally { if (Directory.Exists(work)) Directory.Delete(work, true); }
    }

    [Test]
    public async Task StaleDownloadLockAndCrashCopyAreRecoverable()
    {
        using var install = new Installation();
        var key = new string('F', 64);
        File.WriteAllBytes(Path.Combine(install.Work, key + ".lock"), []);
        File.WriteAllText(Path.Combine(install.Work, key + ".part"), "abc");
        File.WriteAllText(Path.Combine(install.Work, $"{key}.{Guid.NewGuid():N}.tmp"), "abcdef");
        using var entry = new UpdateDownloadCache(install.Work, key);
        entry.Consolidate(10);
        using (var stream = new FileStream(entry.Temporary, FileMode.CreateNew, FileAccess.ReadWrite))
            await entry.RestoreAsync(stream, 10, default);
        await Assert.That(File.ReadAllText(entry.Temporary)).IsEqualTo("abcdef");
        entry.Clear();
    }

    [Test]
    public async Task CacheCleanupSkipsActiveRecentAndUnrelatedFiles()
    {
        using var install = new Installation();
        var key = new string('A', 64);
        var other = Path.Combine(install.Work, "personal.tmp");
        var legacy = Path.Combine(install.Work, Guid.NewGuid().ToString("N") + ".tmp");
        var partial = Path.Combine(install.Work, key + ".part");
        var recent = Path.Combine(install.Work, new string('B', 64) + ".part");
        File.WriteAllText(recent, "recent");
        foreach (var path in new[] { other, legacy, partial })
        {
            File.WriteAllText(path, "old");
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-9));
        }
        using (var active = new UpdateDownloadCache(install.Work, key))
        {
            await Assert.That(() => { using var busy = new UpdateDownloadCache(install.Work, key); }).Throws<IOException>();
            UpdateDownloadCache.Prune(install.Work, DateTime.UtcNow);
            await Assert.That(File.Exists(partial)).IsTrue();
            await Assert.That(File.Exists(legacy)).IsFalse();
        }
        UpdateDownloadCache.Prune(install.Work, DateTime.UtcNow);
        await Assert.That(File.Exists(partial)).IsFalse();
        await Assert.That(File.Exists(other)).IsTrue();
        await Assert.That(File.Exists(recent)).IsTrue();
    }
}
