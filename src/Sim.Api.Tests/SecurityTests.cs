using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;

namespace Sim.Api.Tests;

/// <summary>
/// Tests for the security fixes from the audit report (SECURITY_AUDIT.md).
/// </summary>
[TestClass]
public class SecurityTests : SimulationTestBase
{
    private const string ApiKeyValue = "test-key-123";

    private static Dictionary<string, string?> WithApiKey() => new()
    {
        ["Simulator:ApiKey"] = ApiKeyValue
    };

    private async Task<HttpResponseMessage> PostEntryAsync(
        string route,
        string method = "GET",
        string? bodyRegex = null,
        string? responseBody = "ok",
        string? persistence = null,
        int? timeoutInMs = null,
        string? apiKey = null,
        string? fileName = null)
    {
        var model = new SimulationsDataEntryModel(route, method, persistence ?? SimulationsDataEntryModel.PersistenceAlways,
            SimulationsDataEntryModel.ResponseOK200, responseBody,
            responseContentType: "text/plain", bodyRegex: bodyRegex ?? string.Empty,
            timeoutInMs: timeoutInMs, fileName: fileName);

        if (!String.IsNullOrEmpty(Tape))
            model.AddToTape(Tape);

        var request = new HttpRequestMessage(HttpMethod.Post, "/api/simulations")
        {
            Content = new StringContent(
                System.Text.Json.JsonSerializer.Serialize(model,
                    new System.Text.Json.JsonSerializerOptions
                    {
                        PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase,
                        DefaultIgnoreCondition =
                            System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
                    }),
                Encoding.UTF8, "application/json")
        };

        if (apiKey != null)
            request.Headers.Add("X-Simulator-Key", apiKey);

        return await SimulatorClient.SendAsync(request);
    }

    // ---------- SEC-01: API key protection ----------

    [TestMethod]
    public async Task ApiKey_Write_WithoutKey_Returns401()
    {
        SetUp(settings: WithApiKey());

        var response = await PostEntryAsync("/protected", apiKey: null);

        Assert.AreEqual(401, (int)response.StatusCode, "401 is expected without an API key");
    }

    [TestMethod]
    public async Task ApiKey_Write_WrongKey_Returns401()
    {
        SetUp(settings: WithApiKey());

        var response = await PostEntryAsync("/protected", apiKey: "wrong-key");

        Assert.AreEqual(401, (int)response.StatusCode, "401 is expected with a wrong API key");
    }

    [TestMethod]
    public async Task ApiKey_Purge_WithoutKey_Returns401()
    {
        SetUp(settings: WithApiKey());

        var response = await SimulatorClient.DeleteAsync("/api/simulations/purge");

        Assert.AreEqual(401, (int)response.StatusCode, "401 is expected for purge without an API key");
    }

    [TestMethod]
    public async Task ApiKey_Write_WithCorrectKey_Returns200()
    {
        SetUp(settings: WithApiKey());

        var response = await PostEntryAsync("/protected", apiKey: ApiKeyValue);

        Assert.AreEqual(200, (int)response.StatusCode, "200 is expected with the correct API key");
    }

    [TestMethod]
    public async Task ApiKey_Read_WithoutKey_Returns200()
    {
        SetUp(settings: WithApiKey());

        var response = await SimulatorClient.GetAsync("/api/simulations");

        Assert.AreEqual(200, (int)response.StatusCode, "Read access stays open without an API key");
    }

    [TestMethod]
    public async Task ApiKey_NotConfigured_WriteIsOpen()
    {
        SetUp();

        var response = await PostEntryAsync("/open", apiKey: null);

        Assert.AreEqual(200, (int)response.StatusCode,
            "Without a configured API key, write access stays open (development mode)");
    }

    // ---------- SEC-02: Regex safety ----------

    [TestMethod]
    public async Task InvalidRegex_IsRejected()
    {
        SetUp();

        var response = await PostEntryAsync("/regex", bodyRegex: "[");

        Assert.AreEqual(400, (int)response.StatusCode, "400 is expected for an invalid regex");
        var content = await response.Content.ReadAsStringAsync();
        Assert.Contains("not a valid regular expression", content);
    }

    [TestMethod]
    public async Task RedosPattern_DoesNotHang()
    {
        SetUp();

        // Classic catastrophic backtracking pattern.
        var addResponse = await PostEntryAsync("/redos", method: "POST", bodyRegex: "(a+)+$");
        Assert.AreEqual(200, (int)addResponse.StatusCode);

        var payload = new string('a', 40) + "X";
        var request = new HttpRequestMessage(HttpMethod.Post, "/redos")
        {
            Content = new StringContent(payload, Encoding.UTF8, "text/plain")
        };
        if (!String.IsNullOrEmpty(Tape))
            request.Headers.Add(SimulationsDataEntryModel.TapeHeader, Tape);

        var timer = System.Diagnostics.Stopwatch.StartNew();
        var response = await SimulatorClient.SendAsync(request);
        timer.Stop();

        Assert.IsTrue(timer.Elapsed < TimeSpan.FromSeconds(10),
            $"The request took {timer.Elapsed.TotalSeconds}s. A ReDoS pattern must not hang the service.");
        // The pattern does not match the payload, so no entry is returned.
        Assert.AreEqual(404, (int)response.StatusCode,
            "A non-matching ReDoS pattern should be treated as 'no match'");
    }

    // ---------- SEC-03: No error detail leakage ----------

    [TestMethod]
    public async Task ExceptionHandling_DoesNotLeakDetails()
    {
        var httpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        httpContext.RequestServices = new ServiceCollection()
            .AddLogging()
            .BuildServiceProvider();
        var body = new MemoryStream();
        httpContext.Response.Body = body;

        var logger = new Mock<ILogger<ExceptionHandlingMiddleware>>();
        var middleware = new ExceptionHandlingMiddleware(
            _ => throw new InvalidOperationException("secret internal detail"), logger.Object);

        await middleware.InvokeAsync(httpContext);

        var text = Encoding.UTF8.GetString(body.ToArray());
        Assert.AreEqual(500, httpContext.Response.StatusCode);
        Assert.IsFalse(text.Contains("secret internal detail"),
            "The response must not contain the internal exception message");
        Assert.IsFalse(text.Contains("   at "),
            "The response must not contain a stack trace");
        logger.Verify(l => l.Log(
            LogLevel.Error,
            It.IsAny<EventId>(),
            It.IsAny<It.IsAnyType>(),
            It.IsAny<Exception?>(),
            It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.Once,
            "The full exception must be logged on the server");
    }

    // ---------- SEC-04: Resource limits ----------

    [TestMethod]
    public async Task EntryLimit_RejectsExtraEntries()
    {
        SetUp(settings: new Dictionary<string, string?> { ["Simulator:MaxEntries"] = "1" });

        var first = await PostEntryAsync("/limit1");
        Assert.AreEqual(200, (int)first.StatusCode);

        var second = await PostEntryAsync("/limit2");
        Assert.AreEqual(400, (int)second.StatusCode, "400 is expected when the entry limit is reached");
        var content = await second.Content.ReadAsStringAsync();
        Assert.Contains("Entry limit reached", content);
    }

    private async Task<HttpResponseMessage> PostFileAsync(
        byte[] fileBytes,
        string fileName = "file.txt",
        string route = "/uploaded")
    {
        var multipartContent = new MultipartFormDataContent();
        var fileContent = new ByteArrayContent(fileBytes);
        fileContent.Headers.ContentType =
            new System.Net.Http.Headers.MediaTypeHeaderValue("text/plain");
        multipartContent.Add(fileContent, "file", fileName);
        multipartContent.Add(new StringContent(route), "route");
        multipartContent.Add(new StringContent("GET"), "method");
        multipartContent.Add(new StringContent(SimulationsDataEntryModel.PersistenceAlways), "persistence");
        multipartContent.Add(new StringContent(fileName), "fileName");
        multipartContent.Add(new StringContent("200"), "responseStatusCode");
        multipartContent.Add(new StringContent("text/plain"), "fileContentType");
        if (!String.IsNullOrEmpty(Tape))
            multipartContent.Add(new StringContent(Tape), "tape");

        return await SimulatorClient.PostAsync("/api/simulations/file", multipartContent);
    }

    [TestMethod]
    public async Task FileUpload_EmptyFile_IsRejected()
    {
        SetUp();

        var response = await PostFileAsync([]);

        Assert.AreEqual(400, (int)response.StatusCode,
            "400 is expected for an empty file (the old 'file.Length < 0' check never triggered)");
    }

    [TestMethod]
    public async Task FileUpload_TooLarge_IsRejected()
    {
        SetUp(settings: new Dictionary<string, string?> { ["Simulator:MaxFileBytes"] = "10" });

        var response = await PostFileAsync(new byte[100]);

        Assert.AreEqual(400, (int)response.StatusCode, "400 is expected for an oversized file");
        var content = await response.Content.ReadAsStringAsync();
        Assert.Contains("too large", content);
    }

    [TestMethod]
    public async Task FileUpload_FileName_PathTraversal_IsSanitized()
    {
        SetUp();

        var response = await PostFileAsync(
            Encoding.UTF8.GetBytes("safe content"), fileName: "../../evil.txt", route: "/safe-file");
        Assert.AreEqual(200, (int)response.StatusCode);

        var download = await SimulatorClient.GetAsync("/safe-file");
        Assert.IsTrue(download.IsSuccessStatusCode);
        var disposition = download.Content.Headers.ContentDisposition;
        Assert.IsNotNull(disposition);
        Assert.AreEqual("evil.txt", disposition.FileNameStar ?? disposition.FileName,
            "The file name must be reduced to the file name only, without any path");
        Assert.IsFalse((disposition.FileNameStar ?? disposition.FileName).Contains(".."));
        Assert.IsFalse((disposition.FileNameStar ?? disposition.FileName).Contains('/'));
        Assert.IsFalse((disposition.FileNameStar ?? disposition.FileName).Contains('\\'));
    }

    [TestMethod]
    public async Task FileName_ControlChars_IsRejected()
    {
        SetUp();

        // Multipart form data cannot carry control characters (the HTTP client blocks it),
        // so this test uses the JSON endpoint, which validates the same field.
        var response = await PostEntryAsync("/ctrl-name", fileName: "evil\nfile.txt");

        Assert.AreEqual(400, (int)response.StatusCode,
            "400 is expected for a file name with control characters");
    }

    // ---------- SEC-05: Timeout limit ----------

    [TestMethod]
    public async Task Timeout_TooLarge_IsRejected()
    {
        SetUp();

        var response = await PostEntryAsync("/timeout", timeoutInMs: 99_999_999);

        Assert.AreEqual(400, (int)response.StatusCode, "400 is expected for a timeout above the limit");
    }

    [TestMethod]
    public async Task Timeout_Negative_IsRejected()
    {
        SetUp();

        var response = await PostEntryAsync("/timeout", timeoutInMs: -1);

        Assert.AreEqual(400, (int)response.StatusCode, "400 is expected for a negative timeout");
    }

    // ---------- SEC-08/SEC-14: Security headers ----------

    [TestMethod]
    public async Task SecurityHeaders_ArePresent()
    {
        SetUp();

        var response = await SimulatorClient.GetAsync("/headers-check");

        Assert.IsTrue(response.Headers.Contains("X-Content-Type-Options"),
            "X-Content-Type-Options must be present");
        Assert.AreEqual("nosniff", response.Headers.GetValues("X-Content-Type-Options").First());
        Assert.AreEqual("DENY", response.Headers.GetValues("X-Frame-Options").First());
    }

    // ---------- SEC-09: Swagger exposure ----------

    [TestMethod]
    public async Task Swagger_InProduction_IsHidden()
    {
        SetUp(environment: "Production");

        var response = await SimulatorClient.GetAsync("/swagger/index.html");

        Assert.AreEqual(404, (int)response.StatusCode, "Swagger must be hidden in Production");
    }

    [TestMethod]
    public async Task Swagger_InDevelopment_IsVisible()
    {
        SetUp(environment: "Development");

        var response = await SimulatorClient.GetAsync("/swagger/index.html");

        Assert.AreEqual(200, (int)response.StatusCode, "Swagger must be visible in Development");
    }

    // ---------- SEC-10: Route block list ----------

    [TestMethod]
    [DataRow("//api//simulations//")]
    [DataRow("/API/SIMULATIONS/")]
    [DataRow("/api/simulations/")]
    [DataRow("/swagger/anything")]
    [DataRow("/Swagger/Index.html")]
    public async Task RouteBlockList_Variants_AreRejected(string route)
    {
        SetUp();

        var response = await PostEntryAsync(route);

        Assert.AreEqual(400, (int)response.StatusCode, $"'{route}' must be blocked");
    }

    // ---------- Other input validation ----------

    [TestMethod]
    public async Task InvalidPersistence_Returns400()
    {
        SetUp();

        var response = await PostEntryAsync("/persistence", persistence: "Bogus");

        Assert.AreEqual(400, (int)response.StatusCode,
            "400 is expected for an invalid persistence value (was 500 before the fix)");
    }

    // ---------- SEC-13: Chunked request body matching ----------

    private sealed class NonSeekableStream(Stream inner) : Stream
    {
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get; set; }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            inner.Dispose();
            base.Dispose(disposing);
        }
    }

    [TestMethod]
    public async Task ChunkedRequest_BodyRegexMatching_Works()
    {
        SetUp();

        var addResponse = await PostEntryAsync("/chunked", method: "POST",
            bodyRegex: "chunked-payload", responseBody: "chunked ok");
        Assert.AreEqual(200, (int)addResponse.StatusCode);

        // A non-seekable stream forces chunked transfer encoding (no Content-Length).
        var payload = new NonSeekableStream(new MemoryStream(Encoding.UTF8.GetBytes("hello chunked-payload world")));
        var request = new HttpRequestMessage(HttpMethod.Post, "/chunked")
        {
            Content = new StreamContent(payload)
        };
        if (!String.IsNullOrEmpty(Tape))
            request.Headers.Add(SimulationsDataEntryModel.TapeHeader, Tape);

        var response = await SimulatorClient.SendAsync(request);

        Assert.AreEqual(200, (int)response.StatusCode);
        var content = await response.Content.ReadAsStringAsync();
        Assert.AreEqual("chunked ok", content,
            "Body regex matching must work for chunked requests (no Content-Length header)");
    }

    // ---------- SEC-16: Culture-independent query matching ----------

    [TestMethod]
    public async Task QueryMatching_IsCultureIndependent()
    {
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            // In the Turkish culture, 'I' and 'i' are NOT equal under ignore-case comparison.
            // A culture-dependent comparison would miss this match.
            CultureInfo.CurrentCulture = new CultureInfo("tr-TR");

            SetUp();

            // Entry A does not match the query. It was added first, so a broken matcher
            // would fall back to it.
            await AddSimulatorEntry(new SimulationsDataEntryModel("/cult?X=9", "GET",
                SimulationsDataEntryModel.PersistenceAlways,
                SimulationsDataEntryModel.ResponseOK200, "entry A", responseContentType: "text/plain"));

            // Entry B matches the query with an ordinal ignore-case comparison.
            await AddSimulatorEntry(new SimulationsDataEntryModel("/cult?I=1", "GET",
                SimulationsDataEntryModel.PersistenceAlways,
                SimulationsDataEntryModel.ResponseOK200, "entry B", responseContentType: "text/plain"));

            var response = await SimulatorClient.GetAsync("/cult?i=1");

            Assert.AreEqual(200, (int)response.StatusCode);
            var content = await response.Content.ReadAsStringAsync();
            Assert.AreEqual("entry B", content,
                "Query matching must use ordinal ignore-case, not culture-dependent comparison");
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }
}

/// <summary>
/// Unit tests for the log sanitizer (SEC-11).
/// </summary>
[TestClass]
public class LogSanitizerTests
{
    [TestMethod]
    public void Sanitize_ReplacesControlCharacters()
    {
        var result = Security.LogSanitizer.Sanitize("normal\r\nINJECTED: fake log entry");

        Assert.IsFalse(result.Contains('\r'));
        Assert.IsFalse(result.Contains('\n'));
        Assert.Contains("normal??", result);
    }

    [TestMethod]
    public void Sanitize_LimitsLength()
    {
        var result = Security.LogSanitizer.Sanitize(new string('x', 10_000));

        Assert.IsLessThanOrEqualTo(203, result.Length, "Sanitized output must be capped near 200 characters");
        Assert.EndsWith("...", result);
    }

    [TestMethod]
    public void Sanitize_HandlesNull()
    {
        Assert.AreEqual(string.Empty, Security.LogSanitizer.Sanitize(null));
    }
}
