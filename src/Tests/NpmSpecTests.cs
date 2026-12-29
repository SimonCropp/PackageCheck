public class NpmSpecTests
{
    [Test]
    [Arguments("4.17.21", "Exact widget 4.17.21")]
    [Arguments("=4.17.21", "Exact widget 4.17.21")]
    [Arguments("v4.17.21-beta.1", "Exact widget 4.17.21-beta.1")]
    [Arguments("^4.17.0", "Range widget ^4.17.0")]
    [Arguments("4.17", "Range widget 4.17")]
    [Arguments("latest", "Range widget latest")]
    [Arguments("", "Range widget *")]
    [Arguments("npm:gadget@1.0.0", "Exact gadget 1.0.0")]
    [Arguments("npm:@acme/gadget@^1", "Range @acme/gadget ^1")]
    [Arguments("npm:^1", "Range widget ^1")]
    [Arguments("file:../widget", "Local widget file:../widget")]
    [Arguments("workspace:*", "Local widget workspace:*")]
    [Arguments("acme/widget", "Outside widget https://github.com/acme/widget")]
    [Arguments("acme/widget#v1.2.0", "Outside widget https://github.com/acme/widget")]
    [Arguments("github:acme/widget", "Outside widget https://github.com/acme/widget")]
    [Arguments("git+ssh://git@github.com/acme/widget.git#0123456", "Outside widget https://github.com/acme/widget")]
    [Arguments("https://codeload.github.com/acme/widget/tar.gz/0123456789", "Outside widget https://github.com/acme/widget")]
    [Arguments("https://user:secret@example.com/files/widget-1.0.0.tgz?key=secret", "Outside widget https://example.com")]
    public async Task Parse(string value, string expected)
    {
        var spec = NpmSpec.Parse("widget", value);
        await Assert.That($"{spec.Kind} {spec.Id} {spec.Value}").IsEqualTo(expected);
    }

    [Test]
    [Arguments("lodash", true)]
    [Arguments("@acme/widget", true)]
    [Arguments("JSONStream", true)]
    [Arguments("../lodash", false)]
    [Arguments("@acme/..", false)]
    [Arguments("lodash?x=1", false)]
    [Arguments("lodash\n## Heading", false)]
    [Arguments("", false)]
    public async Task Names(string name, bool valid) =>
        await Assert.That(NpmName.IsValid(name)).IsEqualTo(valid);

    // How a package.json spells the address of a repository
    [Test]
    [Arguments("github:acme/widget")]
    [Arguments("acme/widget")]
    [Arguments("github.com:acme/widget.git")]
    [Arguments("git@github.com:acme/widget.git")]
    [Arguments("git+ssh://git@github.com/acme/widget.git")]
    [Arguments("https://github.com/acme/widget/tree/main/packages/widget")]
    public async Task Repositories(string value) =>
        await Assert.That(RepositoryUrl.Normalize(NpmSpec.ExpandHost(value))).IsEqualTo("https://github.com/acme/widget");

    // jQuery and jquery are two packages, and a file system may not tell them apart
    [Test]
    public async Task FileNamesOfTheirOwn()
    {
        await Assert.That(NpmName.FileName("jquery")).IsEqualTo("jquery");
        await Assert.That(NpmName.FileName("jQuery")).IsEqualTo("j!query");
        await Assert.That(NpmName.FileName("@acme/widget")).IsEqualTo("@acme%002fwidget");
        await Assert.That(NpmName.FileName(new('a', 200))).IsNotEqualTo(NpmName.FileName(new('a', 201)));
        await Assert.That(NpmName.FileName(new('a', 200)).Length).IsLessThan(100);
    }
}
