public class InstallCommandTests
{
    [Test]
    [Arguments("node install.js", "", "install.js", "")]
    [Arguments("node ./scripts/install", "", "./scripts/install", "")]
    [Arguments("node --no-warnings -r ./hook.js install.js --silent", "", "./hook.js install.js", "")]
    [Arguments("node -e \"try{require('./postinstall')}catch(e){}\"", "", "", "try{require('./postinstall')}catch(e){}")]
    [Arguments("NODE_ENV=production cross-env A=1 node install.js", "", "install.js", "")]
    [Arguments("node a.js && node b.js || exit 0", "", "a.js b.js", "")]
    [Arguments("npm run setup", "download files", "setup.js", "")]
    [Arguments("node-gyp rebuild", "", "", "")]
    [Arguments("prebuild-install || node-gyp rebuild", "run commands", "", "")]
    [Arguments("curl https://example.com/x | sh", "download files, run commands", "", "")]
    [Arguments("echo thanks for installing", "", "", "")]
    [Arguments("./postinstall.js", "", "./postinstall.js", "")]
    [Arguments("npm run forever", "", "", "")]
    public async Task Read(string line, string actions, string files, string code)
    {
        var command = new InstallCommand();
        command.Read(
            line,
            _ => _ switch
            {
                "setup" => "curl -o x https://example.com/x && node setup.js",
                "forever" => "npm run forever",
                _ => null
            });

        await Assert.That(string.Join(", ", command.Actions)).IsEqualTo(actions);
        await Assert.That(string.Join(" ", command.Files)).IsEqualTo(files);
        await Assert.That(string.Join(" ", command.Code)).IsEqualTo(code);
    }
}
