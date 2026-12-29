namespace PackageCheck;

/// <summary>
/// What the command lines in "preinstall", "install" and "postinstall" set going.
/// </summary>
sealed class InstallCommand
{
    static readonly string[] downloaders = ["curl", "wget", "iwr", "irm", "invoke-webrequest", "invoke-restmethod", "bitsadmin", "certutil"];
    static readonly string[] harmless = ["echo", "exit", "true", "false", "test", ":", "cd"];
    static readonly string[] runners = ["npm", "yarn", "pnpm", "bun"];
    static readonly string[] prefixes = ["cross-env", "npx", "exec", "env", "is-ci", "cross-env-shell"];

    // Those that run a line of code given on the command line
    static readonly string[] inlineOptions = ["-e", "--eval", "-p", "--print", "-pe"];
    static readonly string[] moduleOptions = ["-r", "--require", "--import"];

    readonly SortedSet<string> actions = new(StringComparer.Ordinal);
    readonly List<string> files = [];
    readonly List<string> code = [];

    /// <summary>
    /// What the commands do themselves, as opposed to what the scripts they start do.
    /// </summary>
    public IReadOnlyCollection<string> Actions => actions;

    /// <summary>
    /// The scripts started, as the command line names them.
    /// </summary>
    public IReadOnlyList<string> Files => files;

    /// <summary>
    /// Code written on the command line.
    /// </summary>
    public IReadOnlyList<string> Code => code;

    /// <param name="command">The command line.</param>
    /// <param name="scripts">The other scripts in the package.json, which one can run by name.</param>
    public void Read(string command, Func<string, string?> scripts) =>
        Read(command, scripts, 0);

    void Read(string command, Func<string, string?> scripts, int depth)
    {
        foreach (var words in Split(command))
        {
            var at = 0;
            while (at < words.Count && (IsAssignment(words[at]) || prefixes.Contains(words[at])))
            {
                at++;
            }

            if (at < words.Count)
            {
                ReadOne(words[at..], scripts, depth);
            }
        }
    }

    // NAME=value ahead of a command
    static bool IsAssignment(string word)
    {
        var equals = word.IndexOf('=');
        return equals > 0 &&
               word[..equals].All(_ => char.IsAsciiLetterOrDigit(_) || _ == '_');
    }

    void ReadOne(List<string> words, Func<string, string?> scripts, int depth)
    {
        var program = Path.GetFileNameWithoutExtension(words[0]).ToLowerInvariant();
        if (program is "node" or "nodejs")
        {
            ReadNode(words);
            return;
        }

        if (downloaders.Contains(program))
        {
            actions.Add(BuildAction.DownloadsFiles);
            return;
        }

        if (runners.Contains(program))
        {
            var name = words.Skip(1).FirstOrDefault(_ => _ is not ("run" or "run-script") && !_.StartsWith('-'));
            if (name != null && scripts(name) is { } other)
            {
                // Scripts can go round in a circle, which npm would run until it was stopped
                if (depth < 5)
                {
                    Read(other, scripts, depth + 1);
                }

                return;
            }
        }

        // What npm does by itself for a package with a binding.gyp is said apart from this
        if (program == "node-gyp" || harmless.Contains(program))
        {
            return;
        }

        // "./install.js", which its first line hands to node
        if (Path.GetExtension(words[0]).ToLowerInvariant() is ".js" or ".cjs" or ".mjs")
        {
            files.Add(words[0]);
            return;
        }

        actions.Add(BuildAction.RunsCommands);
    }

    void ReadNode(List<string> words)
    {
        for (var index = 1; index < words.Count; index++)
        {
            var word = words[index];
            if (inlineOptions.Contains(word))
            {
                if (index + 1 < words.Count)
                {
                    code.Add(words[index + 1]);
                }

                return;
            }

            if (moduleOptions.Contains(word))
            {
                index++;
                if (index < words.Count)
                {
                    files.Add(words[index]);
                }

                continue;
            }

            if (!word.StartsWith('-'))
            {
                files.Add(word);
                return;
            }
        }
    }

    /// <summary>
    /// The separate commands in a command line, each as its words. Quotes hold a word together, and what
    /// joins two commands (&amp;&amp;, ||, ; and |) ends one.
    /// </summary>
    static List<List<string>> Split(string command)
    {
        var commands = new List<List<string>>();
        var words = new List<string>();
        var word = new StringBuilder();
        var quoted = false;
        var quote = '\0';

        void EndWord()
        {
            if (word.Length > 0 || quoted)
            {
                words.Add(word.ToString());
            }

            word.Clear();
            quoted = false;
        }

        void EndCommand()
        {
            EndWord();
            if (words.Count > 0)
            {
                commands.Add(words);
                words = [];
            }
        }

        for (var index = 0; index < command.Length; index++)
        {
            var character = command[index];
            if (quote != '\0')
            {
                if (character == quote)
                {
                    quote = '\0';
                }
                else if (character == '\\' && quote == '"' && index + 1 < command.Length && command[index + 1] is '"' or '\\')
                {
                    word.Append(command[++index]);
                }
                else
                {
                    word.Append(character);
                }
            }
            else if (character is '"' or '\'')
            {
                quote = character;
                quoted = true;
            }
            else if (character is '&' or '|' or ';' or '\n' or '(' or ')')
            {
                EndCommand();
            }
            else if (char.IsWhiteSpace(character))
            {
                EndWord();
            }
            else
            {
                word.Append(character);
            }
        }

        EndCommand();
        return commands;
    }
}
