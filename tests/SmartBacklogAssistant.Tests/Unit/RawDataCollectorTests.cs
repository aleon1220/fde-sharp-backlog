using SmartBacklogAssistant.Services;

namespace SmartBacklogAssistant.Tests.Unit;

public sealed class RawDataCollectorTests
{
    private readonly RawDataCollector _sut = new();

    [Fact]
    public void CollectFromText_WithValidRawNotes_TrimsAndNormalizesNewlines()
    {
        var input = "  Title: Export CSV\r\nContext: Large dataset  \r\n";

        var result = _sut.CollectFromText(input);

        Assert.Equal("Title: Export CSV\nContext: Large dataset", result);
    }

    [Fact]
    public void CollectFromGoal_ProducesOnlyTheSuppliedGoalWithoutSyntheticRequirements()
    {
        var result = _sut.CollectFromGoal("Implement account recovery");

        Assert.Equal("Goal: Implement account recovery", result);
        Assert.DoesNotContain("Context:", result);
        Assert.DoesNotContain("Requirement:", result);
        Assert.DoesNotContain("Precondition:", result);
        Assert.DoesNotContain("Expected Outcome:", result);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\r\n\t")]
    public void CollectFromText_WithEmptyOrWhitespace_ThrowsInvalidOperationException(string invalidInput)
    {
        Assert.Throws<InvalidOperationException>(() => _sut.CollectFromText(invalidInput));
    }

    [Fact]
    public void CollectFromFile_WhenFileDoesNotExist_ThrowsFileNotFoundException()
    {
        var missingPath = Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}.txt");

        Assert.Throws<FileNotFoundException>(() => _sut.CollectFromFile(missingPath));
    }

    [Fact]
    public void ParseInlineGoalModifiers_ExtractsPipeDetailsAndSearchFlagOutsideQuotes()
    {
        var parsed = RawDataCollector.ParseInlineGoalModifiers(
            "\"Check | verify\" Geocaching 2026 hiding movie theme | Include official dates and rules --search");

        Assert.Equal("\"Check | verify\" Geocaching 2026 hiding movie theme", parsed.GoalExpression);
        Assert.Equal("Include official dates and rules", parsed.InlineDetails);
        Assert.True(parsed.EnableWebSearch);
    }

    [Fact]
    public void ParseInlineGoalModifiers_WithPlainGoal_ReturnsUnchangedGoalWithoutSearch()
    {
        var parsed = RawDataCollector.ParseInlineGoalModifiers("Implement account recovery");

        Assert.Equal("Implement account recovery", parsed.GoalExpression);
        Assert.Null(parsed.InlineDetails);
        Assert.False(parsed.EnableWebSearch);
    }

    [Fact]
    public void CollectFromGoalWithContext_WithDetailsWebAndRefinement_FormatsAllSections()
    {
        var collected = _sut.CollectFromGoalWithContext(
            goalOrTitle: "Check Geocaching 2026 hiding movie theme",
            details: "Verify souvenir window\nConfirm HQ blog post rules",
            webResearchFindings: "- HQ announced 2026 hiding campaign",
            previousDraftSummary: "Title: Draft 1",
            refinementInstructions: "Add timeline checklist");

        Assert.Contains("Goal: Check Geocaching 2026 hiding movie theme", collected);
        Assert.Contains("Context:\nVerify souvenir window\nConfirm HQ blog post rules", collected);
        Assert.Contains("Web Research Findings:\n- HQ announced 2026 hiding campaign", collected);
        Assert.Contains("Previous Draft:\nTitle: Draft 1", collected);
        Assert.Contains("Refinement Instructions:\nAdd timeline checklist", collected);
    }

    [Theory]
    [InlineData(null, RawDataCollector.DefaultMaxInputBytes)]
    [InlineData("", RawDataCollector.DefaultMaxInputBytes)]
    [InlineData("   ", RawDataCollector.DefaultMaxInputBytes)]
    [InlineData("4096", 4096)]
    [InlineData("128KB", 131072)]
    [InlineData("2MB", 2097152)]
    [InlineData("512", RawDataCollector.DefaultMaxInputBytes)]
    [InlineData("not-a-size", RawDataCollector.DefaultMaxInputBytes)]
    public void ResolveMaxInputBytes_ParsesSizesAndEnforcesMinimumOrDefault(string? rawValue, int expectedBytes)
    {
        Assert.Equal(expectedBytes, RawDataCollector.ResolveMaxInputBytes(rawValue));
    }

    [Fact]
    public void CollectFromText_And_CollectFromFile_StripAnsiControlAndBidiCharactersWhilePreservingTabsAndNewlines()
    {
        var payload = "Title: Audit\u001B[31m Export\u001B[0m\tPhase 1\n" +
                      "\u001B]8;;https://evil.invalid\u0007Click\u001B]8;;\u0007\u0007\u007F" +
                      "Context: Safe\u202EOverride\u2066Notes\r\n";

        var fromText = _sut.CollectFromText(payload);
        var textReport = _sut.LastIngestionReport;

        Assert.Equal("Title: Audit Export\tPhase 1\nClickContext: SafeOverrideNotes", fromText);
        Assert.NotNull(textReport);
        Assert.True(textReport.RemovedControlSequences > 0);
        Assert.False(textReport.WasTruncated);

        var tempFile = Path.Combine(Path.GetTempPath(), $"sba-sanitize-{Guid.NewGuid():N}.txt");
        try
        {
            File.WriteAllText(tempFile, payload);
            var fromFile = _sut.CollectFromFile(tempFile);
            var fileReport = _sut.LastIngestionReport;

            Assert.Equal(fromText, fromFile);
            Assert.NotNull(fileReport);
            Assert.Equal(tempFile, fileReport.Source);
            Assert.True(fileReport.RemovedControlSequences >= textReport.RemovedControlSequences);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public void CollectFromFile_And_CollectFromText_EnforceCustomMaxInputBytesWithoutSplittingUtf8()
    {
        var collector = new RawDataCollector(maxInputBytes: 2048);

        // Multi-byte UTF-8 sequence ("é") repeated beyond 6000 bytes
        var longText = "Title: Multi-byte UTF8 Guardrail\n" + string.Concat(Enumerable.Repeat(" café", 1000));
        var truncatedText = collector.CollectFromText(longText);
        var textReport = collector.LastIngestionReport;

        Assert.NotNull(textReport);
        Assert.True(textReport.WasTruncated);
        Assert.Equal(2048, textReport.MaxInputBytes);
        Assert.True(textReport.OriginalBytes > 6000);
        Assert.InRange(textReport.RetainedBytes, 1, 2048);
        Assert.DoesNotContain('\uFFFD', truncatedText);

        var tempFile = Path.Combine(Path.GetTempPath(), $"sba-large-{Guid.NewGuid():N}.txt");
        try
        {
            File.WriteAllText(tempFile, longText);
            var truncatedFile = collector.CollectFromFile(tempFile);
            var fileReport = collector.LastIngestionReport;

            Assert.NotNull(fileReport);
            Assert.True(fileReport.WasTruncated);
            Assert.Equal(tempFile, fileReport.Source);
            Assert.True(fileReport.OriginalBytes > 6000);
            Assert.InRange(fileReport.RetainedBytes, 1, 2048);
            Assert.DoesNotContain('\uFFFD', truncatedFile);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public void InputSanitizer_StripUnsafeControlCharacters_HandlesNullCleanAndEscapes()
    {
        Assert.Equal(new SanitizedText(string.Empty, 0), InputSanitizer.StripUnsafeControlCharacters(null));
        Assert.Equal(new SanitizedText("clean\ttext\n", 0), InputSanitizer.StripUnsafeControlCharacters("clean\ttext\n"));

        var dirty = "\u001B[2JHello\u009B31m\u0085C1\u202EWorld\u0000";
        var cleaned = InputSanitizer.StripUnsafeControlCharacters(dirty);
        Assert.Equal("HelloC1World", cleaned.Text);
        Assert.True(cleaned.WasModified);
        Assert.True(cleaned.RemovedCount >= 3);
    }

    [Fact]
    public void EgressSecretScanner_DetectsAllCredentialPatternsAndAppliesPolicyTransitions()
    {
        var privateKeyHeader = "-----BEGIN RSA " + "PRIVATE KEY-----";
        var awsKey = "AKIA" + "IOSFODNN7EXAMPLE";
        var geminiKey = "AIza" + "SyDummyTestKey12345678901234567890";
        var githubToken = "ghp_" + "SyntheticTestToken1234567890";
        var openAiKey = "sk-proj-" + "SyntheticOpenAiKey1234567890";
        var xaiKey = "xai-" + "SyntheticXaiKey12345678901234";
        var connString = "Server=db.internal;Database=app;Password=" + "TestPassw0rd123!;";
        var credentialedUrl = "https://svc:" + "secretPass99@git.internal/repo.git";

        var sample = string.Join('\n',
        [
            "Notes header",
            privateKeyHeader,
            $"aws_access_key_id = {awsKey}",
            $"gemini={geminiKey}",
            $"token={githubToken}",
            $"openai={openAiKey}",
            $"grok={xaiKey}",
            connString,
            $"mirror={credentialedUrl}"
        ]);

        var findings = EgressSecretScanner.Scan(sample);
        var kinds = findings.Select(static f => f.Kind).ToHashSet(StringComparer.Ordinal);

        Assert.Contains("Private key block", kinds);
        Assert.Contains("AWS access key", kinds);
        Assert.Contains("Google API key", kinds);
        Assert.Contains("GitHub token", kinds);
        Assert.Contains("OpenAI/Anthropic API key", kinds);
        Assert.Contains("xAI API key", kinds);
        Assert.Contains("Connection string credential", kinds);
        Assert.Contains("Credentialed URL", kinds);

        // Offline / clean / warn / block / override policy evaluation
        Assert.Equal(EgressAction.None, EgressSecretScanner.Evaluate(sample, inputTruncated: true, willEgress: false, strictEgress: true, allowSensitive: false).Action);
        Assert.Equal(EgressAction.None, EgressSecretScanner.Evaluate("Clean goal description", inputTruncated: false, willEgress: true, strictEgress: true, allowSensitive: false).Action);
        Assert.Equal(EgressAction.Warn, EgressSecretScanner.Evaluate(sample, inputTruncated: false, willEgress: true, strictEgress: false, allowSensitive: false).Action);
        Assert.Equal(EgressAction.Block, EgressSecretScanner.Evaluate(sample, inputTruncated: false, willEgress: true, strictEgress: true, allowSensitive: false).Action);
        Assert.Equal(EgressAction.Block, EgressSecretScanner.Evaluate("Clean text", inputTruncated: true, willEgress: true, strictEgress: true, allowSensitive: false).Action);
        Assert.Equal(EgressAction.Override, EgressSecretScanner.Evaluate(sample, inputTruncated: true, willEgress: true, strictEgress: true, allowSensitive: true).Action);
    }

    [Fact]
    public void PreservePendingAttachmentMetrics_CarriesTruncationIntoCollectFromGoalWithContextAndResetsOnNextFile()
    {
        var collector = new RawDataCollector(maxInputBytes: 2048);
        collector.PreservePendingAttachmentMetrics(wasTruncated: true, extraOriginalBytes: 4000, removedControlSequences: 3);

        collector.CollectFromGoalWithContext("Draft roadmap @spec.txt", details: "Focus on Q1");
        var report = collector.LastIngestionReport;

        Assert.NotNull(report);
        Assert.True(report.WasTruncated);
        Assert.True(report.OriginalBytes > 4000);
        Assert.Equal(3, report.RemovedControlSequences);

        // Next clean text read starts with empty pending telemetry.
        collector.CollectFromText("Clean note");
        Assert.NotNull(collector.LastIngestionReport);
        Assert.False(collector.LastIngestionReport!.WasTruncated);
        Assert.Equal(0, collector.LastIngestionReport.RemovedControlSequences);
    }
}
