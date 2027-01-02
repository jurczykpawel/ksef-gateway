using System.Text.RegularExpressions;

namespace KSeFGateway.Api.Tests;

public class DeploymentSettingsTests
{
    [Theory]
    [InlineData("GATEWAY_API_KEY")]
    [InlineData("GATEWAY_LICENSE")]
    [InlineData("TRUSTED_PROXY_SECRET")]
    [InlineData("TRUSTED_PROXY_HEADER")]
    [InlineData("KSEF_TOKEN")]
    [InlineData("KSEF_NIP")]
    [InlineData("KSEF_ENV")]
    [InlineData("KSEF_SDK_ENDPOINTS")]
    [InlineData("KSEF_CONTEXTS_FILE")]
    [InlineData("KSEF_CERT_PATH")]
    [InlineData("KSEF_KEY_PATH")]
    [InlineData("KSEF_KEY_PASSWORD")]
    [InlineData("KSEF_CERT_CONTENT")]
    [InlineData("KSEF_KEY_CONTENT")]
    [InlineData("PDF_SERVICE_URL")]
    [InlineData("PDF_SERVICE_SECRET")]
    [InlineData("PDF_SERVICE_TIMEOUT_SECONDS")]
    public void Compose_PassesSettingToApi(string name) => AssertPassed("ksef-api", name);

    [Theory]
    [InlineData("PDF_SERVICE_SECRET")]
    [InlineData("PDF_MAX_CONCURRENT_RENDERS")]
    [InlineData("KSEF_ENV")]
    [InlineData("KSEF_QR_URL")]
    public void Compose_PassesSettingToPdf(string name) => AssertPassed("ksef-pdf", name);

    [Fact]
    public void Compose_UsesEverySettingFromEnvExample()
    {
        var compose = Read("docker-compose.yml");
        var names = Regex.Matches(Read(".env.example"), @"(?m)^(?:# )?([A-Z][A-Z0-9_]+)=").Select(m => m.Groups[1].Value);
        Assert.DoesNotContain(names, name => !compose.Contains("${" + name));
    }

    [Fact]
    public void Compose_PublishesApiOnLoopbackByDefault() =>
        Assert.Contains("\"${KSEF_API_BIND:-127.0.0.1}:${KSEF_API_PORT:-8080}:8080\"", Read("docker-compose.yml"));

    [Theory]
    [InlineData("TRUSTED_PROXY_SECRET", "TrustedProxySecret", true)]
    [InlineData("TRUSTED_PROXY_HEADER", "TrustedProxyHeader", false)]
    [InlineData("GATEWAY_LICENSE", "GatewayLicense", true)]
    [InlineData("PDF_SERVICE_SECRET", "PdfServiceSecret", true)]
    public void AwsTemplate_ExposesOptionalSetting(string name, string parameter, bool secret)
    {
        var template = Read("deploy/aws/template.yaml");
        var declaration = Regex.Match(template, $@"(?m)^  {parameter}:\n(?:    .*\n)+").Value;
        Assert.Contains("Default: ''", declaration);
        Assert.Equal(secret, declaration.Contains("NoEcho: true"));
        Assert.Contains($"{name}: !Ref {parameter}", template);
    }

    [Theory]
    [InlineData("TRUSTED_PROXY_SECRET", "trustedProxySecret", true, 1)]
    [InlineData("TRUSTED_PROXY_HEADER", "trustedProxyHeader", false, 1)]
    [InlineData("GATEWAY_LICENSE", "gatewayLicense", true, 1)]
    [InlineData("PDF_SERVICE_SECRET", "pdfServiceSecret", true, 2)]
    public void AzureTemplate_ExposesOptionalSetting(string name, string parameter, bool secret, int containers)
    {
        var template = Read("deploy/azure/main.bicep");
        Assert.Matches((secret ? @"@secure\(\)\n" : @"(?<!@secure\(\)\n)") + $"param {parameter} string = ''", template);
        Assert.Equal(containers, Regex.Matches(template, $"name: '{name}'").Count);
    }

    [Fact]
    public void RenderBlueprint_SharesGeneratedPdfSecret()
    {
        var services = Regex.Split(Read("render.yaml"), @"(?m)^  - type: web\n");
        Assert.Matches(@"- key: PDF_SERVICE_SECRET\n\s+generateValue: true\n", services[1]);
        Assert.Matches(@"- key: PDF_SERVICE_SECRET\n\s+fromService:\n\s+name: ksef-api\n\s+type: web\n\s+envVarKey: PDF_SERVICE_SECRET\n", services[2]);
    }

    private static void AssertPassed(string service, string name)
    {
        var block = Regex.Match(Read("docker-compose.yml"), $@"(?m)^  {service}:\n(?:(?:    .*)?\n)+").Value;
        Assert.Matches($@"(?m)^      - {name}=", block);
    }

    private static string Read(string path)
    {
        var directory = new DirectoryInfo(Directory.Exists("/repo") ? "/repo" : AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(directory.FullName, "docker-compose.yml")))
            directory = directory.Parent ?? throw new DirectoryNotFoundException("Cannot locate the gateway project files.");
        return File.ReadAllText(Path.Combine(directory.FullName, path)).ReplaceLineEndings("\n");
    }
}
