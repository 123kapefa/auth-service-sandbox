namespace AuthService.Core.Features.Auth.ReturnUrls;

/// <summary>Параметр в адресе возврата (перед #фрагментом): одноимённый параметр, подложенный в return_to, заменяется — итог сообщает только сервис.</summary>
public static class ReturnQuery
{
    public static string With(string returnTo, string name, string value)
    {
        ArgumentNullException.ThrowIfNull(returnTo);
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(value);

        int hash = returnTo.IndexOf('#', StringComparison.Ordinal);
        string beforeHash = hash < 0 ? returnTo : returnTo[..hash];
        string fragment = hash < 0 ? string.Empty : returnTo[hash..];
        int question = beforeHash.IndexOf('?', StringComparison.Ordinal);
        string path = question < 0 ? beforeHash : beforeHash[..question];
        List<string> parameters = question < 0
            ? []
            : [.. beforeHash[(question + 1)..]
                .Split('&', StringSplitOptions.RemoveEmptyEntries)
                .Where(parameter => !string.Equals(parameter.Split('=')[0], name, StringComparison.Ordinal))];
        parameters.Add($"{name}={Uri.EscapeDataString(value)}");
        return $"{path}?{string.Join('&', parameters)}{fragment}";
    }
}
