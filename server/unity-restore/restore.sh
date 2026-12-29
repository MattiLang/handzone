set -eu
dotnet /cli/NuGetForUnity.Cli.dll restore /unity

# Unity treats these Roslyn source generators as runtime plugins before
# NuGetForUnity can configure them. A trailing tilde excludes them from import.
for dir in Assets/Packages/System.Text.Json.*/analyzers; do
    [ -d "$dir" ] || continue
    mv -T "$dir" "$dir~"
done
