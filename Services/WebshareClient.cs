using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using Jellyfin.Plugin.Webshare.Models;

namespace Jellyfin.Plugin.Webshare.Services;

/// <summary>Minimal Webshare API client for authentication, search, and file downloads.</summary>
public sealed class WebshareClient : IWebshareClient
{
    private static readonly Uri ApiRoot = new("https://webshare.cz/api/");
    private static readonly HttpClient HttpClient = new(new HttpClientHandler
    {
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
    })
    {
        Timeout = TimeSpan.FromSeconds(30)
    };

    private readonly SemaphoreSlim _loginLock = new(1, 1);
    private string? _sessionToken;

    /// <inheritdoc />
    public async Task TestLoginAsync(CancellationToken cancellationToken)
    {
        _sessionToken = null;
        await GetSessionTokenAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<WebshareSearchResult> SearchAsync(SearchRequest request, CancellationToken cancellationToken)
    {
        var limit = Math.Clamp(request.Limit, 1, 100);
        var offset = Math.Max(0, request.Offset);
        var sort = request.Sort is "recent" or "rating" or "largest" or "smallest" ? request.Sort : "rating";
        var response = await PostAsync("search", new Dictionary<string, string>
        {
            ["what"] = request.Query.Trim(),
            ["sort"] = sort,
            ["limit"] = limit.ToString(CultureInfo.InvariantCulture),
            ["offset"] = offset.ToString(CultureInfo.InvariantCulture),
            ["category"] = "video",
            ["wst"] = await GetSessionTokenAsync(cancellationToken).ConfigureAwait(false)
        }, cancellationToken).ConfigureAwait(false);

        var files = response.Elements("file").Select(file => new WebshareFile(
            Value(file, "ident"),
            Value(file, "name"),
            LongValue(file, "size"),
            NullIfEmpty(Value(file, "img")),
            Value(file, "type"),
            Value(file, "password") == "1")).Where(file => file.Ident.Length > 0).ToArray();

        return new WebshareSearchResult((int)LongValue(response, "total"), files);
    }

    /// <inheritdoc />
    public async Task<string> ResolveDownloadUrlAsync(string ident, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(ident))
        {
            throw new ArgumentException("A Webshare file identifier is required.", nameof(ident));
        }

        var response = await PostAsync("file_link", new Dictionary<string, string>
        {
            ["ident"] = ident,
            ["download_type"] = "video_stream",
            ["force_https"] = "1",
            ["wst"] = await GetSessionTokenAsync(cancellationToken).ConfigureAwait(false)
        }, cancellationToken).ConfigureAwait(false);

        var link = Value(response, "link");
        if (!Uri.TryCreate(link, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            throw new WebshareApiException("Webshare returned an invalid or non-HTTPS stream URL.");
        }

        return uri.ToString();
    }

    /// <inheritdoc />
    public async Task<HttpResponseMessage> OpenDownloadAsync(string downloadUrl, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, downloadUrl);
        return await DownloadHttpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
    }

    private static readonly HttpClient DownloadHttpClient = new(new HttpClientHandler
    {
        AutomaticDecompression = DecompressionMethods.None,
        AllowAutoRedirect = true
    })
    {
        Timeout = Timeout.InfiniteTimeSpan
    };

    private async Task<string> GetSessionTokenAsync(CancellationToken cancellationToken)
    {
        if (!string.IsNullOrEmpty(_sessionToken))
        {
            return _sessionToken;
        }

        await _loginLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!string.IsNullOrEmpty(_sessionToken))
            {
                return _sessionToken;
            }

            var configuration = Plugin.Instance?.Configuration
                ?? throw new WebshareApiException("The plugin has not been initialized.");
            if (string.IsNullOrWhiteSpace(configuration.Username) || string.IsNullOrEmpty(configuration.Password))
            {
                throw new WebshareApiException("Configure the Webshare username and password in the plugin settings first.");
            }

            var saltResponse = await PostAsync("salt", new Dictionary<string, string>
            {
                ["username_or_email"] = configuration.Username.Trim()
            }, cancellationToken).ConfigureAwait(false);
            var salt = Value(saltResponse, "salt");
            if (string.IsNullOrEmpty(salt))
            {
                throw new WebshareApiException("Webshare did not return a password salt.");
            }

            var passwordDigest = PasswordDigest(configuration.Password, salt);
            var loginResponse = await PostAsync("login", new Dictionary<string, string>
            {
                ["username_or_email"] = configuration.Username.Trim(),
                ["password"] = passwordDigest,
                ["keep_logged_in"] = configuration.KeepLoggedIn ? "1" : "0"
            }, cancellationToken).ConfigureAwait(false);

            _sessionToken = Value(loginResponse, "token");
            if (string.IsNullOrEmpty(_sessionToken))
            {
                throw new WebshareApiException("Webshare did not return a session token.");
            }

            return _sessionToken;
        }
        finally
        {
            _loginLock.Release();
        }
    }

    private static async Task<XElement> PostAsync(string operation, IDictionary<string, string> fields, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(ApiRoot, operation + "/"))
        {
            Content = new FormUrlEncodedContent(fields)
        };
        request.Headers.TryAddWithoutValidation("Accept", "text/xml; charset=UTF-8");
        request.Headers.TryAddWithoutValidation("X-Requested-With", "XMLHttpRequest");
        request.Headers.Referrer = new Uri("https://webshare.cz/");

        using var response = await HttpClient.SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        XElement root;
        try
        {
            root = XDocument.Parse(body, LoadOptions.None).Root
                ?? throw new WebshareApiException("Webshare returned an empty XML response.");
        }
        catch (System.Xml.XmlException exception)
        {
            throw new WebshareApiException("Webshare returned an unreadable response: " + exception.Message);
        }

        if (!string.Equals(Value(root, "status"), "OK", StringComparison.OrdinalIgnoreCase))
        {
            var message = Value(root, "message");
            var code = Value(root, "code");
            throw new WebshareApiException(!string.IsNullOrEmpty(message) ? message : "Webshare API error " + code);
        }

        return root;
    }

    private static string PasswordDigest(string password, string salt)
    {
        var crypt = Md5Crypt.Hash(password, salt);
        return Convert.ToHexString(SHA1.HashData(Encoding.ASCII.GetBytes(crypt))).ToLowerInvariant();
    }

    private static string Value(XElement element, string name) =>
        element.Element(name)?.Value.Trim() ?? string.Empty;

    private static long LongValue(XElement element, string name) =>
        long.TryParse(Value(element, name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : 0;

    private static string? NullIfEmpty(string value) => string.IsNullOrWhiteSpace(value) ? null : value;
}

/// <summary>MD5-Crypt implementation used by the Webshare password protocol.</summary>
internal static class Md5Crypt
{
    private const string Magic = "$1$";
    private const string Alphabet = "./0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";

    public static string Hash(string password, string salt)
    {
        var cleanSalt = salt.Replace(Magic, string.Empty, StringComparison.Ordinal).Split('$')[0];
        if (cleanSalt.Length > 8) cleanSalt = cleanSalt[..8];

        var passwordBytes = Encoding.UTF8.GetBytes(password);
        var saltBytes = Encoding.UTF8.GetBytes(cleanSalt);
        using var initial = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        initial.AppendData(passwordBytes);
        initial.AppendData(Encoding.ASCII.GetBytes(Magic));
        initial.AppendData(saltBytes);
        var alternate = MD5.HashData(Concat(passwordBytes, saltBytes, passwordBytes));
        for (var remaining = passwordBytes.Length; remaining > 0; remaining -= 16)
        {
            initial.AppendData(alternate.AsSpan(0, Math.Min(16, remaining)));
        }

        for (var count = passwordBytes.Length; count > 0; count >>= 1)
        {
            if ((count & 1) != 0)
            {
                initial.AppendData(new byte[] { 0 });
            }
            else
            {
                initial.AppendData(passwordBytes.AsSpan(0, 1));
            }
        }

        var digest = initial.GetHashAndReset();
        for (var i = 0; i < 1000; i++)
        {
            using var round = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
            if ((i & 1) != 0) round.AppendData(passwordBytes); else round.AppendData(digest);
            if (i % 3 != 0) round.AppendData(saltBytes);
            if (i % 7 != 0) round.AppendData(passwordBytes);
            if ((i & 1) != 0) round.AppendData(digest); else round.AppendData(passwordBytes);
            digest = round.GetHashAndReset();
        }

        var encoded = new StringBuilder(22);
        Encode24(encoded, digest[0], digest[6], digest[12], 4);
        Encode24(encoded, digest[1], digest[7], digest[13], 4);
        Encode24(encoded, digest[2], digest[8], digest[14], 4);
        Encode24(encoded, digest[3], digest[9], digest[15], 4);
        Encode24(encoded, digest[4], digest[10], digest[5], 4);
        Encode24(encoded, 0, 0, digest[11], 2);
        return Magic + cleanSalt + "$" + encoded;
    }

    private static void Encode24(StringBuilder output, int b2, int b1, int b0, int count)
    {
        var value = (b2 << 16) | (b1 << 8) | b0;
        for (var i = 0; i < count; i++)
        {
            output.Append(Alphabet[value & 0x3f]);
            value >>= 6;
        }
    }

    private static byte[] Concat(params byte[][] arrays)
    {
        var result = new byte[arrays.Sum(array => array.Length)];
        var offset = 0;
        foreach (var array in arrays)
        {
            Buffer.BlockCopy(array, 0, result, offset, array.Length);
            offset += array.Length;
        }

        return result;
    }
}
