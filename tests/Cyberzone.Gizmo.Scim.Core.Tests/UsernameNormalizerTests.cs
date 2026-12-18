using Cyberzone.Gizmo.Scim.Core.Sync;

namespace Cyberzone.Gizmo.Scim.Core.Tests;

public class UsernameNormalizerTests
{
    [Theory]
    [InlineData("john", "john")]
    [InlineData("John Doe", "John_Doe")]
    [InlineData("  a  b  ", "a_b")]
    [InlineData("a/b\\c:d*e?f\"g<h>i|j", "a_b_c_d_e_f_g_h_i_j")]
    [InlineData("name.", "name")]
    [InlineData("name...", "name")]
    [InlineData("CON", "CON_")]
    [InlineData("com1", "com1_")]
    [InlineData("nul.txt", "nul_.txt")]
    [InlineData("CON.a.b", "CON_.a.b")]
    [InlineData("Иван_Петров", "Иван_Петров")]
    [InlineData("", "user")]
    [InlineData("///", "user")]
    [InlineData("user@example.com", "user@example.com")]
    public void Normalize_applies_gizmo_rules(string input, string expected)
    {
        Assert.Equal(expected, UsernameNormalizer.Normalize(input));
    }

    [Fact]
    public void Normalize_cuts_to_30_chars_without_trailing_dot()
    {
        var result = UsernameNormalizer.Normalize("abcdefghijklmnopqrstuvwxyz012.456789");
        Assert.Equal("abcdefghijklmnopqrstuvwxyz012", result);
        Assert.True(result.Length <= UsernameNormalizer.MaxLength);
    }

    [Fact]
    public void Normalize_escapes_reserved_name_with_extension_within_limit()
    {
        var result = UsernameNormalizer.Normalize("nul.01234567890123456789012345");
        Assert.Equal("nul_.0123456789012345678901234", result);
        Assert.Equal(UsernameNormalizer.MaxLength, result.Length);
        Assert.True(UsernameNormalizer.IsValid(result));
        Assert.NotEqual("nul", Path.GetFileNameWithoutExtension(result), StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void MakeUnique_appends_suffix_within_limit()
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "abcdefghijklmnopqrstuvwxyz0123", "abcdefghijklmnopqrstuvwxyz01_2" };
        var result = UsernameNormalizer.MakeUnique("abcdefghijklmnopqrstuvwxyz0123456", taken.Contains);
        Assert.Equal("abcdefghijklmnopqrstuvwxyz01_3", result);
    }

    [Fact]
    public void MakeUnique_is_case_insensitive_through_callback()
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Player" };
        Assert.Equal("player_2", UsernameNormalizer.MakeUnique("player", taken.Contains));
    }

    [Fact]
    public void Settings_validate_accepts_valid_attribute_names()
    {
        var settings = new ScimSettings
        {
            LinkAttributeName = "AuthentikId",
            AllowedAttributes = { "Level", "Discord_Id", new string('a', FieldLimits.AttributeName) },
        };

        settings.Validate();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Has Space")]
    [InlineData("AttributeNameThatIsDefinitelyWayLongerThan45Chars")]
    public void Settings_validate_rejects_invalid_link_attribute_name(string name)
    {
        var settings = new ScimSettings { LinkAttributeName = name };
        Assert.Throws<InvalidOperationException>(() => settings.Validate());
    }

    [Theory]
    [InlineData("Bad Name")]
    [InlineData("AttributeNameThatIsDefinitelyWayLongerThan45Chars")]
    public void Settings_validate_rejects_invalid_allowed_attribute_name(string name)
    {
        var settings = new ScimSettings { AllowedAttributes = { name } };
        Assert.Throws<InvalidOperationException>(() => settings.Validate());
    }

    [Fact]
    public void Settings_validate_rejects_undefined_enum_values()
    {
        var badDelete = new ScimSettings { DeleteMode = (DeleteMode)99 };
        Assert.Throws<InvalidOperationException>(() => badDelete.Validate());

        var badActive = new ScimSettings { ActiveSyncMode = (ActiveSyncMode)99 };
        Assert.Throws<InvalidOperationException>(() => badActive.Validate());
    }

    [Fact]
    public void FieldLimits_clip_does_not_split_surrogate_pairs()
    {
        var value = new string('a', 4) + "\U0001F600"; // 6 UTF-16 code units, emoji at index 4..5
        var clipped = FieldLimits.Clip(value, 5);
        Assert.Equal("aaaa", clipped);
    }
}
