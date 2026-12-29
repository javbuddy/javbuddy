using Bunit;
using Javbuddy.Components.Pages;
using Javbuddy.Models;
using Javbuddy.Services.Backups;
using Javbuddy.Services.Common;
using Javbuddy.Tests.TestSupport;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NSubstitute;

namespace Javbuddy.Tests.Components.Pages;

public class SystemBackupsTests : InteractiveBunitContext
{
    private readonly IBackupService backups = Substitute.For<IBackupService>();
    private readonly IBackupSettingsService settings = Substitute.For<IBackupSettingsService>();
    private readonly IHostApplicationLifetime lifetime = Substitute.For<IHostApplicationLifetime>();

    private static BackupEntry Entry(string name, BackupKind kind, int day, int movies = 12) => new(
        name, kind, 10_800_000,
        new BackupManifest("0.3.9", new DateTime(2026, 11, day, 4, 0, 0, DateTimeKind.Utc), "2026_Init", movies, 5, 7, 3));

    public SystemBackupsTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        settings.GetStoredAsync(Arg.Any<CancellationToken>()).Returns(new BackupSettings());
        settings.GetEffectiveAsync(Arg.Any<CancellationToken>()).Returns(new BackupSettings());
        backups.ListAsync(Arg.Any<CancellationToken>()).Returns([
            Entry("javbuddy-auto-20261102-040000.zip", BackupKind.Auto, 2),
            Entry("javbuddy-manual-20261101-040000.zip", BackupKind.Manual, 1, movies: 1234),
        ]);
        Services.AddSingleton(backups);
        Services.AddSingleton(settings);
        Services.AddSingleton(lifetime);
    }

    [Fact]
    public void UntilTheListLoads_TheCardsStandWithSlots_NotNoBackupsYet()
    {
        var pending = new TaskCompletionSource<IReadOnlyList<BackupEntry>>();
        backups.ListAsync(Arg.Any<CancellationToken>()).Returns(pending.Task);

        var cut = Render<SystemBackups>();

        Assert.Contains("Automatic Backups", cut.Markup);
        Assert.NotEmpty(cut.FindAll("[aria-busy] .backups-list .skeleton"));
        Assert.True(cut.Find("#backup-now").HasAttribute("disabled"));
        Assert.DoesNotContain("No backups yet.", cut.Markup);
        Assert.DoesNotContain("Loading…", cut.Markup);

        pending.SetResult([]);

        cut.WaitForAssertion(() => Assert.Contains("No backups yet.", cut.Markup));
        Assert.Empty(cut.FindAll(".skeleton"));
        Assert.False(cut.Find("#backup-now").HasAttribute("disabled"));
    }

    [Fact]
    public void Import_OfAFileOverTheLimit_IsRefusedBeforeUploadingIt()
    {
        backups.CheckImportSize(5).Returns("Too large to import.");
        var cut = Render<SystemBackups>();

        cut.FindComponent<InputFile>().UploadFiles(InputFileContent.CreateFromText("12345", "big.zip"));

        cut.WaitForAssertion(() => Assert.Contains("Too large to import.", cut.Find(".alert-danger").TextContent));
        backups.DidNotReceiveWithAnyArgs().ImportAsync(default!, default);
    }

    [Fact]
    public void TheHandedOverFirstScreen_RoundTripsThroughJson()
    {
        var screen = new SystemBackups.BackupsFirstScreen(
            new BackupSettings { RetentionDays = 4 }, new BackupSettings { FrequencyDays = 2 },
            [Entry("javbuddy-auto-20261102-040000.zip", BackupKind.Auto, 2)]);

        var back = HandoverJson.RoundTrip(screen);

        Assert.Equal(4, back.Stored.RetentionDays);
        Assert.Equal(2, back.Effective.FrequencyDays);
        Assert.Equal(screen.Entries[0], Assert.Single(back.Entries));
    }

    [Fact]
    public void ListsEachBackupWithItsVersionSizeKindAndCounts()
    {
        var cut = Render<SystemBackups>();

        var rows = cut.FindAll(".backups-row");
        Assert.Equal(2, rows.Count);
        Assert.Contains("0.3.9", rows[0].TextContent);
        Assert.Contains("Automatic", rows[0].TextContent);
        Assert.Contains("10.3 MB", rows[0].TextContent);
        Assert.Contains("Manual", rows[1].TextContent);
        Assert.Contains("1,234 Movies", rows[1].TextContent);
        Assert.Contains("0 / 2", cut.Find(".backups-count").TextContent);
    }

    [Fact]
    public void LabelsTheBackupsKeptBeforeARestoreOrAnUpgrade()
    {
        backups.ListAsync(Arg.Any<CancellationToken>()).Returns([
            Entry("javbuddy-pre-upgrade-20261104-040000.zip", BackupKind.PreUpgrade, 4),
            Entry("javbuddy-pre-restore-20261103-040000.zip", BackupKind.PreRestore, 3),
        ]);

        var cut = Render<SystemBackups>();

        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".backups-row").Count));
        var rows = cut.FindAll(".backups-row");
        Assert.Contains("Pre-upgrade", rows[0].TextContent);
        Assert.Contains("Pre-restore", rows[1].TextContent);
    }

    [Fact]
    public void ShowsTheStoredSettings_AndSavesEdits()
    {
        var cut = Render<SystemBackups>();
        Assert.Equal("10", cut.Find("#backup-retention").GetAttribute("value"));
        Assert.Equal("1", cut.Find("#backup-frequency").GetAttribute("value"));

        cut.Find("#backup-retention").Change("30");
        cut.Find("#backup-frequency").Change("7");
        cut.Find("#backup-save").Click();

        settings.Received(1).SaveAsync(Arg.Is<BackupSettings>(s => s.RetentionDays == 30 && s.FrequencyDays == 7 && s.Enabled), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("#backup-frequency", "0", "between 1 and 36500 days")]
    [InlineData("#backup-retention", "999999", "36500")]
    public void RejectsAnInvalidNumberOfDays_WithoutSaving(string input, string days, string expectedError)
    {
        var cut = Render<SystemBackups>();

        cut.Find(input).Change(days);
        cut.Find("#backup-save").Click();

        Assert.Contains(expectedError, cut.Find(".alert-danger").TextContent);
        settings.DidNotReceive().SaveAsync(Arg.Any<BackupSettings>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public void Save_ShowsAFailureInsteadOfEndingTheCircuit()
    {
        settings.SaveAsync(Arg.Any<BackupSettings>(), Arg.Any<CancellationToken>()).Returns(Task.FromException(new InvalidOperationException("database is locked")));
        var cut = Render<SystemBackups>();

        cut.Find("#backup-save").Click();

        Assert.Contains("database is locked", cut.Find(".alert-danger").TextContent);
        Assert.False(cut.Find("#backup-save").HasAttribute("disabled"));
    }

    [Fact]
    public void Filtering_DropsSelectedBackupsItHides_SoDeleteNeverRemovesThemOutOfView()
    {
        backups.DeleteAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(OperationResult.Ok());
        var cut = Render<SystemBackups>();
        cut.Find(".backups-count input").Change(true);

        cut.Find(".backups-filter").Input("manual");
        cut.Find("#backup-delete").Click();
        cut.Find(".delete-confirm-confirm-btn").Click();

        backups.Received(1).DeleteAsync("javbuddy-manual-20261101-040000.zip", Arg.Any<CancellationToken>());
        backups.DidNotReceive().DeleteAsync("javbuddy-auto-20261102-040000.zip", Arg.Any<CancellationToken>());
    }

    [Fact]
    public void TwoBackupsOfTheSameMinute_AreToldApart_InTheListTheFilterAndTheRestoreDialog()
    {
        var first = Entry("a.zip", BackupKind.Manual, 1);
        var second = first with { FileName = "b.zip", Manifest = first.Manifest with { CreatedUtc = first.Manifest.CreatedUtc.AddSeconds(35) } };
        backups.ListAsync(Arg.Any<CancellationToken>()).Returns([second, first]);
        var cut = Render<SystemBackups>();
        var shown = DateTimeText.LocalDateAndTimeWithSeconds(second.Manifest.CreatedUtc);
        Assert.EndsWith(":35", shown);
        Assert.Equal([shown, DateTimeText.LocalDateAndTimeWithSeconds(first.Manifest.CreatedUtc)], cut.FindAll(".backups-row-title").Select(r => r.TextContent));

        cut.Find(".backups-filter").Input(shown);
        cut.Find(".backups-row input[type=checkbox]").Change(true);
        cut.Find("#backup-restore").Click();

        Assert.Single(cut.FindAll(".backups-row"));
        Assert.Contains($"from the backup made {shown}", cut.Markup);
    }

    [Fact]
    public void AFieldSetByEnvironmentIsReadOnlyAndShowsTheEffectiveValue()
    {
        settings.IsSetByEnvironment(nameof(BackupSettings.FrequencyDays)).Returns(true);
        settings.GetEffectiveAsync(Arg.Any<CancellationToken>()).Returns(new BackupSettings { FrequencyDays = 3 });

        var cut = Render<SystemBackups>();

        var input = cut.Find("#backup-frequency");
        Assert.True(input.HasAttribute("disabled"));
        Assert.Equal("3", input.GetAttribute("value"));
        Assert.Contains("Backup__FrequencyDays", cut.Markup);
    }

    [Fact]
    public void BackupNow_CreatesAManualBackup()
    {
        backups.CreateAsync(BackupKind.Manual, Arg.Any<CancellationToken>()).Returns(Entry("javbuddy-manual-20261103-040000.zip", BackupKind.Manual, 3));
        var cut = Render<SystemBackups>();

        cut.Find("#backup-now").Click();

        backups.Received(1).CreateAsync(BackupKind.Manual, Arg.Any<CancellationToken>());
        Assert.Contains("Backup created", cut.Find(".alert-success").TextContent);
    }

    [Fact]
    public void RestoreAndExport_NeedExactlyOneSelectedBackup()
    {
        var cut = Render<SystemBackups>();
        Assert.True(cut.Find("#backup-restore").HasAttribute("disabled"));
        Assert.Empty(cut.FindAll("#backup-export"));

        cut.FindAll(".backups-row input[type=checkbox]")[0].Change(true);
        Assert.False(cut.Find("#backup-restore").HasAttribute("disabled"));
        Assert.Equal("downloads/backups/javbuddy-auto-20261102-040000.zip", cut.Find("#backup-export").GetAttribute("href"));

        cut.FindAll(".backups-row input[type=checkbox]")[1].Change(true);
        Assert.True(cut.Find("#backup-restore").HasAttribute("disabled"));
        Assert.Empty(cut.FindAll("#backup-export"));
        Assert.False(cut.Find("#backup-delete").HasAttribute("disabled"));
    }

    [Fact]
    public void Restore_AsksForConfirmation_ThenStagesItAndOffersARestart()
    {
        backups.StageRestoreAsync("javbuddy-auto-20261102-040000.zip", Arg.Any<CancellationToken>()).Returns(OperationResult.Ok());
        var cut = Render<SystemBackups>();
        cut.FindAll(".backups-row input[type=checkbox]")[0].Change(true);

        cut.Find("#backup-restore").Click();
        backups.DidNotReceive().StageRestoreAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
        cut.Find("#backup-restore-confirm").Click();

        backups.Received(1).StageRestoreAsync("javbuddy-auto-20261102-040000.zip", Arg.Any<CancellationToken>());
        Assert.Contains("A restore is staged", cut.Find(".alert-warning").TextContent);

        cut.Find(".alert-warning button").Click();
        lifetime.Received(1).StopApplication();
    }

    [Fact]
    public void Restore_ShowsWhyABackupCannotBeRestored()
    {
        backups.StageRestoreAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(OperationResult.Fail("made by a newer version"));
        var cut = Render<SystemBackups>();
        cut.FindAll(".backups-row input[type=checkbox]")[0].Change(true);

        cut.Find("#backup-restore").Click();
        cut.Find("#backup-restore-confirm").Click();

        Assert.Contains("made by a newer version", cut.Find(".alert-danger").TextContent);
        Assert.Empty(cut.FindAll(".alert-warning"));
    }

    [Fact]
    public void Delete_RemovesEverySelectedBackupAfterConfirming()
    {
        backups.DeleteAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(OperationResult.Ok());
        var cut = Render<SystemBackups>();
        cut.Find(".backups-count input").Change(true);

        cut.Find("#backup-delete").Click();
        backups.DidNotReceive().DeleteAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
        cut.Find(".delete-confirm-confirm-btn").Click();

        backups.Received(1).DeleteAsync("javbuddy-auto-20261102-040000.zip", Arg.Any<CancellationToken>());
        backups.Received(1).DeleteAsync("javbuddy-manual-20261101-040000.zip", Arg.Any<CancellationToken>());
    }

    [Fact]
    public void Filter_NarrowsTheList()
    {
        var cut = Render<SystemBackups>();

        cut.Find(".backups-filter").Input("manual");

        Assert.Single(cut.FindAll(".backups-row"));
    }

    [Fact]
    public void ShowsTheRestartBannerWhenARestoreIsAlreadyStaged()
    {
        backups.RestorePending.Returns(true);

        var cut = Render<SystemBackups>();

        Assert.Contains("A restore is staged", cut.Find(".alert-warning").TextContent);
    }

    [Theory]
    [InlineData(false, "Could not reload the list of backups: database is locked")]
    [InlineData(true, "The operation failed: disk full")]
    public void AListThatCantBeReloaded_SaysWhy_ButNotOverTheActionsOwnError(bool actionFails, string expected)
    {
        backups.CreateAsync(BackupKind.Manual, Arg.Any<CancellationToken>())
            .Returns(_ => actionFails ? throw new IOException("disk full") : Entry("javbuddy-manual-20261103-040000.zip", BackupKind.Manual, 3));
        var cut = Render<SystemBackups>();
        backups.ListAsync(Arg.Any<CancellationToken>()).Returns(Task.FromException<IReadOnlyList<BackupEntry>>(new InvalidOperationException("database is locked")));

        cut.Find("#backup-now").Click();

        Assert.Equal(expected, cut.Find(".alert-danger").TextContent);
        Assert.False(cut.Find("#backup-now").HasAttribute("disabled"));
    }

    [Fact]
    public void CancelRestore_DropsTheStagedRestore_AndTheBanner()
    {
        backups.RestorePending.Returns(true);
        backups.CancelRestoreAsync(Arg.Any<CancellationToken>()).Returns(_ =>
        {
            backups.RestorePending.Returns(false);
            return OperationResult.Ok();
        });
        var cut = Render<SystemBackups>();

        cut.Find("#backup-restore-cancel").Click();

        cut.WaitForAssertion(() => Assert.Contains("Restore cancelled", cut.Find(".alert-success").TextContent));
        Assert.Empty(cut.FindAll(".alert-warning"));
        lifetime.DidNotReceive().StopApplication();
    }

    [Fact]
    public void CancelRestore_ThatFails_SaysSoAndKeepsTheBanner()
    {
        backups.RestorePending.Returns(true);
        backups.CancelRestoreAsync(Arg.Any<CancellationToken>()).Returns(OperationResult.Fail("Still staged."));
        var cut = Render<SystemBackups>();

        cut.Find("#backup-restore-cancel").Click();

        cut.WaitForAssertion(() => Assert.Contains("Still staged.", cut.Find(".alert-danger").TextContent));
        Assert.Contains("A restore is staged", cut.Find(".alert-warning").TextContent);
    }
}
