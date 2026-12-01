namespace MongoTui.Infrastructure.Mongo.Cli;

internal static class ShellScript
{
    public const string MarkerVariable = "MONGOTUI_RESULT_MARKER";
    public const string ScriptVariable = "MONGOTUI_SCRIPT";

    public const string StartResult = "process.stdout.write(process.env." + MarkerVariable + ");";

    public const string Evaluate = $$"""
        (async () => {
            const write = process.stdout.write.bind(process.stdout);
            const marker = process.env.{{MarkerVariable}};
            const script = process.env.{{ScriptVariable}};
            delete process.env.{{MarkerVariable}};
            delete process.env.{{ScriptVariable}};
            const stringify = EJSON.stringify.bind(EJSON);
            const render = printjson;
            const isError = require('node:util').types.isNativeError;
            let result = await (0, eval)(__asyncRewrite(script));
            if (result === undefined) return;

            const type = result?.[Symbol.for('@@mongosh.shellApiType')];
            if (type === 'Cursor' || type === 'AggregationCursor') {
                const documents = [];
                const limit = await config.get('displayBatchSize');
                while (documents.length < limit && await result.hasNext())
                    documents.push(await result.next());
                result = documents;
            }

            let json;
            try {
                const value = isError(result)
                    ? { ...result, message: result.message, stack: result.stack, name: result.name }
                    : result;
                json = stringify(value, undefined, 2, { relaxed: false });
            } catch {
                // A formatting failure must not turn a completed script into a failed query.
            }
            if (json === undefined) await render(result);
            else write(marker + json + '\n\x1e');
        })()
        """;

    // Mongosh handles these commands before passing JavaScript to its async rewriter.
    public static bool IsShellCommand(string script)
    {
        var text = script.AsSpan().Trim();
        if (text.EndsWith(';')) text = text[..^1];
        var separator = 0;
        while (separator < text.Length && !char.IsWhiteSpace(text[separator])) separator++;
        return text[..separator] is "use" or "show" or "it" or "exit" or "quit" or "cls"
            && !text[separator..].TrimStart().StartsWith('(');
    }
}
