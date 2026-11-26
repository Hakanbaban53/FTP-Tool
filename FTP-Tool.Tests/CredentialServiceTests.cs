using FTP_Tool.Services;

namespace FTP_Tool.Tests;

/// <summary>
/// Talks to the real Windows Credential Manager. Every test uses a unique throw-away
/// category so nothing real is touched, and all entries are removed afterwards.
/// </summary>
public sealed class CredentialServiceTests : IDisposable
{
    private readonly string _category = "unittest-" + Guid.NewGuid().ToString("N");
    private readonly List<(string Host, string User)> _created = new();

    private void Save(string host, string user, string pass)
    {
        _created.Add((host, user));
        CredentialService.Save(host, user, pass, _category);
    }

    public void Dispose()
    {
        foreach (var (h, u) in _created)
            CredentialService.Delete(h, u, _category);
    }

    [Fact]
    public void Save_then_load_roundtrips()
    {
        Save("ftp.example.com", "alice", "s3cret!");
        var c = CredentialService.Load("ftp.example.com", "alice", _category);
        Assert.NotNull(c);
        Assert.Equal("alice", c!.Value.Username);
        Assert.Equal("s3cret!", c.Value.Password);
    }

    [Fact]
    public void Unicode_password_survives()
    {
        const string pw = "şifre-İıĞğ-Üü-Öö-Çç-日本語-😀";
        Save("h", "u", pw);
        Assert.Equal(pw, CredentialService.Load("h", "u", _category)!.Value.Password);
    }

    [Fact]
    public void Long_password_survives()
    {
        var pw = new string('x', 500);
        Save("h", "u", pw);
        Assert.Equal(pw, CredentialService.Load("h", "u", _category)!.Value.Password);
    }

    [Fact]
    public void Load_of_unknown_credential_returns_null()
    {
        Assert.Null(CredentialService.Load("nope.example.com", "nobody", _category));
    }

    [Fact]
    public void Saving_again_overwrites()
    {
        Save("h", "u", "one");
        Save("h", "u", "two");
        Assert.Equal("two", CredentialService.Load("h", "u", _category)!.Value.Password);
    }

    [Fact]
    public void Saving_empty_password_deletes_the_entry()
    {
        Save("h", "u", "pw");
        CredentialService.Save("h", "u", "", _category);
        Assert.Null(CredentialService.Load("h", "u", _category));
    }

    [Fact]
    public void Delete_removes_entry_and_is_safe_when_missing()
    {
        Save("h", "u", "pw");
        CredentialService.Delete("h", "u", _category);
        Assert.Null(CredentialService.Load("h", "u", _category));
        CredentialService.Delete("h", "u", _category); // second delete must not throw
    }

    [Fact]
    public void Categories_are_isolated()
    {
        Save("h", "u", "ftp-pw");
        var other = _category + "-other";
        try
        {
            CredentialService.Save("h", "u", "other-pw", other);
            Assert.Equal("ftp-pw", CredentialService.Load("h", "u", _category)!.Value.Password);
            Assert.Equal("other-pw", CredentialService.Load("h", "u", other)!.Value.Password);
        }
        finally { CredentialService.Delete("h", "u", other); }
    }

    [Fact]
    public void Same_host_different_users_are_separate()
    {
        Save("h", "alice", "pa");
        Save("h", "bob", "pb");
        Assert.Equal("pa", CredentialService.Load("h", "alice", _category)!.Value.Password);
        Assert.Equal("pb", CredentialService.Load("h", "bob", _category)!.Value.Password);
    }

    [Fact]
    public void Load_tolerates_whitespace_around_host_and_user()
    {
        Save("h", "u", "pw");
        Assert.Equal("pw", CredentialService.Load(" h ", " u ", _category)!.Value.Password);
    }

    [Fact]
    public void ListSavedCredentials_returns_our_entries_by_category()
    {
        Save("h1", "u1", "p");
        Save("h2", "u2", "p");
        var list = CredentialService.ListSavedCredentials(_category);
        Assert.Equal(2, list.Length);
        Assert.Contains(list, c => c.Host == "h1" && c.Username == "u1");
        Assert.Contains(list, c => c.Host == "h2" && c.Username == "u2");
        Assert.All(list, c => Assert.Equal(_category, c.Category));
    }

    [Fact]
    public void GetAvailableCategories_includes_ours()
    {
        Save("h", "u", "p");
        Assert.Contains(_category, CredentialService.GetAvailableCategories(), StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void Empty_category_is_rejected()
    {
        Assert.Throws<ArgumentException>(() => CredentialService.Save("h", "u", "p", ""));
        Assert.Throws<ArgumentException>(() => CredentialService.Load("h", "u", ""));
        Assert.Throws<ArgumentException>(() => CredentialService.Delete("h", "u", ""));
    }
}
