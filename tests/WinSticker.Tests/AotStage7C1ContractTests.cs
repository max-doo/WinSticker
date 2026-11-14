namespace WinSticker.Tests;

public sealed class AotStage7C1ContractTests
{
    [Fact]
    public void StoreNativeAot_PackagesRustModuleAndRemovesManagedRuntimeMetadata()
    {
        string project = Read("src/WinSticker/WinSticker.csproj");

        foreach (string token in new[]
                 {
                     "PrepareWinStickerStoreNativeAotPayload",
                     "BeforeTargets=\"_ComputeAppxPackagePayload\"",
                     "DependsOnTargets=\"BuildWinStickerRustNative\"",
                     "<TargetPath>winsticker_native.dll</TargetPath>",
                     "<TargetPath>winsticker_native.pdb</TargetPath>",
                     "WinSticker.deps.json",
                     "WinSticker.runtimeconfig.json"
                 })
        {
            Assert.Contains(token, project, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void StoreBuild_ExcludesDonationQrAssets()
    {
        string project = Read("src/WinSticker/WinSticker.csproj");
        string storeAudit = Read("scripts/audit-store-native-aot-package.ps1");
        string about = Read("src/WinSticker/ViewModels/SettingsViewModel.AboutAndUpdates.cs");

        Assert.Contains(
            "<Content Remove=\"Assets\\wechat-qrcode.jpg\" />",
            project,
            StringComparison.Ordinal);
        Assert.Contains(
            "<Content Remove=\"Assets\\Support\\*.png\" />",
            project,
            StringComparison.Ordinal);
        Assert.Contains(
            "<Content Include=\"Assets\\wechat-qrcode.jpg\" Condition=\"'$(WinStickerDistribution)' != 'Store'\">",
            project,
            StringComparison.Ordinal);
        Assert.Contains(
            "<Content Include=\"Assets\\Support\\*.png\" Condition=\"'$(WinStickerDistribution)' != 'Store'\">",
            project,
            StringComparison.Ordinal);
        // Direct payloads must actually carry the support QR images: without
        // explicit copy metadata the files never reach the publish directory
        // and the support dialog renders empty placeholders.
        Assert.Contains(
            "<CopyToPublishDirectory>Always</CopyToPublishDirectory>",
            project,
            StringComparison.Ordinal);
        Assert.Contains("'wechat-qrcode'", storeAudit, StringComparison.Ordinal);
        Assert.Contains("'Assets/Support/'", storeAudit, StringComparison.Ordinal);
        Assert.Contains(
            "DonationQrCodeVisibility",
            about,
            StringComparison.Ordinal);
    }

    [Fact]
    public void ReleaseGates_IncludeLocalSearchServiceOnlyInDirectPayloads()
    {
        string retail = Read("scripts/publish-aot-retail.ps1");
        string stage7c1 = Read("scripts/build-stage-7c1-distribution.ps1");
        string storeAudit = Read("scripts/audit-store-native-aot-package.ps1");
        Assert.Contains("WinSticker.SearchService.exe", retail, StringComparison.Ordinal);
        Assert.Contains("ThirdParty/FindMyFiles/LICENSE.txt", retail, StringComparison.Ordinal);
        Assert.Contains("$searchServiceMachine = Get-PeMachine", stage7c1, StringComparison.Ordinal);
        Assert.Contains("WinSticker.SearchService.exe", storeAudit, StringComparison.Ordinal);
        Assert.DoesNotContain("EverythingSdk.dll", retail, StringComparison.Ordinal);
    }

    [Fact]
    public void DirectInstallers_KeepSearchServiceForCleanUninstall()
    {
        foreach (string installer in new[] { "installer/WinSticker.iss", "installer/WinSticker.arm64.iss" })
        {
            string script = Read(installer);
            Assert.Contains("WinSticker.SearchService.exe\"; DestDir: \"{app}\"; Flags: ignoreversion; Check: IsAdminInstallMode", script, StringComparison.Ordinal);
            Assert.Contains("Exec(SearchService, 'setup'", script, StringComparison.Ordinal);
            Assert.Contains("RaiseException('WinSticker search service setup failed", script, StringComparison.Ordinal);
        }

        string uninstall = Read("installer/WinSticker.Uninstall.iss");
        Assert.Contains("Exec(SearchService, 'uninstall --purge-data'", uninstall, StringComparison.Ordinal);
        Assert.Contains("RaiseException('WinSticker search service removal failed", uninstall, StringComparison.Ordinal);
    }

    [Fact]
    public void StoreBuild_ExposesNativeAotAndStoreUploadModesWithStableOutputRoot()
    {
        string script = Read("scripts/build-store-msix.ps1");

        foreach (string token in new[]
                 {
                     "[switch]$NativeAot",
                     "StoreUpload",
                     "WinStickerAotAudit=true",
                     "PublishAot=true",
                     "WinStickerRustNative=true",
                     "WinStickerRustCrtLinkage=Static",
                     "UapAppxPackageBuildMode=$PackageBuildMode",
                     "$appxPackageDir",
                     "Get-WinStickerMsvcEnvironment -Platform $Platform",
                     "Enter-WinStickerMsvcEnvironment -Toolchain $msvcEnvironment",
                     "Exit-WinStickerMsvcEnvironment -State $environmentState"
                 })
        {
            Assert.Contains(token, script, StringComparison.Ordinal);
        }

        Assert.DoesNotContain(
            "-p:VCToolsInstallDir=",
            script,
            StringComparison.Ordinal);
    }

    [Fact]
    public void StoreAudit_RequiresNativePayloadIdentitySymbolsAndStrictAbsenceList()
    {
        string script = Read("scripts/audit-store-native-aot-package.ps1");

        foreach (string token in new[]
                 {
                     "WinSticker",
                     "Microsoft.WindowsAppRuntime.2",
                     "winsticker_native.dll",
                     "WinSticker\\.deps\\.json",
                     "WinSticker\\.runtimeconfig\\.json",
                     "winsticker_search_core",
                     "WinSticker\\.Updater",
                     "HasClrHeader",
                     "publishPayloadHashesMatch",
                     "WinSticker.pdb",
                     "winsticker_native.pdb",
                     "signingAndWackExecuted = $false"
                 })
        {
            Assert.Contains(token, script, StringComparison.Ordinal);
        }

        // The working-tree fingerprint is the audit's reproducibility
        // evidence and must not be dropped from the snapshot again.
        Assert.Contains("Fingerprint", script, StringComparison.Ordinal);

        System.Text.RegularExpressions.Match minimumVersionMatch =
            System.Text.RegularExpressions.Regex.Match(
                script,
                @"frameworkDependency\.MinVersion\s+-lt\s+\[version\]""(?<version>\d+\.\d+\.\d+\.\d+)""",
                System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        Assert.True(minimumVersionMatch.Success, "Store audit must enforce a Windows App Runtime minimum version.");
        Assert.Equal(new Version(2, 5, 1, 0), Version.Parse(minimumVersionMatch.Groups["version"].Value));
    }

    [Fact]
    public void InstallerSources_SupportNativeAotFallbackAndBundledRuntimeModes()
    {
        foreach (string relativePath in new[]
                 {
                     "installer/WinSticker.iss",
                     "installer/WinSticker.arm64.iss"
                 })
        {
            string installer = Read(relativePath);
            Assert.Contains("#define WinStickerBundledRuntime 0", installer, StringComparison.Ordinal);
            Assert.Contains("#define WinStickerNativeAot 0", installer, StringComparison.Ordinal);
            Assert.Contains("#if WinStickerBundledRuntime", installer, StringComparison.Ordinal);
            Assert.Contains("#elif WinStickerNativeAot", installer, StringComparison.Ordinal);
            Assert.Contains("winsticker_native.dll", installer, StringComparison.Ordinal);
            Assert.Contains("WinSticker.InstallManifest.txt", installer, StringComparison.Ordinal);
            Assert.Contains("CleanupWinStickerInstall", installer, StringComparison.Ordinal);
            Assert.Contains("WinSticker.LegacyBundledRuntimeFiles.txt", installer, StringComparison.Ordinal);
            Assert.Contains("Flags: dontcopy", installer, StringComparison.Ordinal);
        }

        string migration = Read("installer/WinSticker.Migration.iss");
        Assert.Contains("if not DirectInstallUpgrade", migration, StringComparison.Ordinal);

        foreach (string relativePath in new[]
                 {
                     "installer/WinSticker.Dependencies.iss",
                     "installer/WinSticker.Dependencies.arm64.iss"
                 })
        {
            string dependencies = Read(relativePath);
            Assert.Contains("#if WinStickerNativeAot", dependencies, StringComparison.Ordinal);
            Assert.Contains("ShouldInstallDotNetRuntime := False", dependencies, StringComparison.Ordinal);
            Assert.Contains(
                "ShouldInstallWindowsAppRuntime := not IsWindowsAppRuntime25Installed",
                dependencies,
                StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(
        "installer/WinSticker.Dependencies.iss",
        "X64",
        "https://aka.ms/windowsappsdk/2.5/2.5.1/windowsappruntimeinstall-x64.exe",
        "https://download.microsoft.com/download/de664922-b046-432f-bb2a-54aec3c5f1f6/WindowsAppRuntimeInstall-x64.exe")]
    [InlineData(
        "installer/WinSticker.Dependencies.arm64.iss",
        "ARM64",
        "https://aka.ms/windowsappsdk/2.5/2.5.1/windowsappruntimeinstall-arm64.exe",
        "https://download.microsoft.com/download/83fdef97-1ca8-491d-80f3-a94b5adc5b1c/WindowsAppRuntimeInstall-arm64.exe")]
    public void DirectInstaller_RequiresWindowsAppRuntime25ForMatchingArchitecture(
        string relativePath,
        string architecture,
        string primaryUrl,
        string fallbackUrl)
    {
        string dependencies = Read(relativePath);

        Assert.Contains("function IsWindowsAppRuntime25Installed: Boolean;", dependencies, StringComparison.Ordinal);
        Assert.DoesNotContain("IsWindowsAppRuntime22Installed", dependencies, StringComparison.Ordinal);
        Assert.Contains($"WindowsAppRuntimeUrl = '{primaryUrl}';", dependencies, StringComparison.Ordinal);
        Assert.Contains($"WindowsAppRuntimeFallbackUrl = '{fallbackUrl}';", dependencies, StringComparison.Ordinal);

        System.Text.RegularExpressions.MatchCollection minimumVersionMatches =
            System.Text.RegularExpressions.Regex.Matches(
                dependencies,
                @"\.Version\s+-ge\s+\[version\]''(?<version>\d+\.\d+\.\d+\.\d+)''",
                System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        Assert.Equal(2, minimumVersionMatches.Count);
        foreach (System.Text.RegularExpressions.Match match in minimumVersionMatches)
        {
            Version minimumVersion = Version.Parse(match.Groups["version"].Value);
            Assert.Equal(new Version(2, 5, 1, 0), minimumVersion);
            Assert.True(new Version(2, 4, 0, 0) < minimumVersion, "Windows App Runtime 2.4 must not satisfy the 2.5.1 app contract.");
            Assert.True(new Version(2, 5, 1, 0) >= minimumVersion, "Windows App Runtime 2.5.1 must satisfy the app contract.");
        }

        Assert.Equal(
            2,
            System.Text.RegularExpressions.Regex.Matches(
                dependencies,
                $@"\.Architecture\s+-eq\s+''{architecture}''",
                System.Text.RegularExpressions.RegexOptions.CultureInvariant).Count);
    }

    [Fact]
    public void DistributionWorkflow_UsesNativeX64AndArm64RunnersAndPreservesEvidenceBoundaries()
    {
        string workflow = Read(".github/workflows/distribution-audit.yml");
        string orchestrator = Read("scripts/build-stage-7c1-distribution.ps1");

        foreach (string token in new[]
                 {
                     "windows-2025-vs2026",
                     "windows-11-vs2026-arm",
                     "build-stage-7c1-distribution.ps1",
                     "stage7c1-${{ matrix.rid }}-distribution",
                     "Cross-architecture evidence manifest",
                     "physicalUserDeviceExecuted",
                     "signingExecuted",
                     "wackExecuted",
                     "inPlaceUpgradeExecuted"
                 })
        {
            Assert.Contains(token, workflow, StringComparison.Ordinal);
        }

        foreach (string token in new[]
                 {
                     "publish-aot-audit.ps1",
                     "publish-arm64-aot-static-audit.ps1",
                     "WinStickerNativeAot=1",
                     "WinStickerBundledRuntime=1",
                     @"Programs\Inno Setup 6\ISCC.exe",
                     "/DMyAppReleaseDir=$directPublishDirectory",
                     "/F$installerOutputBaseName",
                     "WinSticker.InstallManifest.txt",
                     "windowsAppRuntimeDependencySkipped = $true",
                     "$storeBuildArguments = @{",
                     "PackageBuildMode = \"StoreUpload\"",
                     "installerInstallationExecuted = $false",
                     "msixInstallationExecuted = $false",
                     "storeFlightExecuted = $false"
                 })
        {
            Assert.Contains(token, orchestrator, StringComparison.Ordinal);
        }
    }

    private static string Read(string relativePath) =>
        File.ReadAllText(TestPaths.FromRepository(relativePath));
}
