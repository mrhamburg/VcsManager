namespace VcsManager.Internal;

internal static class RepositoryDisplayName
{
    public static string Format(string? owner, string? project, string name)
    {
        var hasOwner = !string.IsNullOrWhiteSpace(owner);
        var hasProject = !string.IsNullOrWhiteSpace(project);

        return (hasOwner, hasProject) switch
        {
            (true, true) => $"{owner}/{project}/{name}",
            (true, false) => $"{owner}/{name}",
            (false, true) => $"{project}/{name}",
            _ => name,
        };
    }

    public static string Format(RepositoryRef repository)
    {
        ArgumentNullException.ThrowIfNull(repository);
        return Format(repository.Owner, repository.Project, repository.Name);
    }

    public static string? FormatScope(string? owner, string? project)
    {
        if (string.IsNullOrWhiteSpace(owner) && string.IsNullOrWhiteSpace(project))
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(owner))
        {
            return project;
        }

        return string.IsNullOrWhiteSpace(project) ? owner : $"{owner}/{project}";
    }
}
