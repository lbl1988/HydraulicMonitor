using HydraulicMonitor.Application.Auth;
using HydraulicMonitor.Contracts.Auth;

namespace HydraulicMonitor.UnitTests.Auth;

public sealed class PasswordHasherTests
{
    [Fact]
    public void Hash_ProducesSelfDescribingFormat()
    {
        var hash = PasswordHasher.Hash("secret123");

        var parts = hash.Split('$');
        Assert.Equal(4, parts.Length);
        Assert.Equal("PBKDF2", parts[0]);
        Assert.Equal("210000", parts[1]);
        Assert.Equal(16, Convert.FromBase64String(parts[2]).Length); // 16 字节盐
        Assert.Equal(32, Convert.FromBase64String(parts[3]).Length); // 32 字节哈希
    }

    [Fact]
    public void Verify_CorrectPassword_ReturnsTrue()
    {
        var hash = PasswordHasher.Hash("secret123");
        Assert.True(PasswordHasher.Verify("secret123", hash));
    }

    [Fact]
    public void Verify_WrongPassword_ReturnsFalse()
    {
        var hash = PasswordHasher.Hash("secret123");
        Assert.False(PasswordHasher.Verify("wrong", hash));
    }

    [Fact]
    public void Hash_SamePasswordTwice_DifferentSaltDifferentHash()
    {
        var h1 = PasswordHasher.Hash("secret123");
        var h2 = PasswordHasher.Hash("secret123");
        Assert.NotEqual(h1, h2); // 随机盐 → 哈希不同
        Assert.True(PasswordHasher.Verify("secret123", h1));
        Assert.True(PasswordHasher.Verify("secret123", h2));
    }

    [Fact]
    public void Hash_EmptyPassword_Throws()
    {
        Assert.Throws<ArgumentException>(() => PasswordHasher.Hash(""));
    }

    [Fact]
    public void Verify_MalformedStoredHash_ReturnsFalse()
    {
        Assert.False(PasswordHasher.Verify("x", "not-a-hash"));
        Assert.False(PasswordHasher.Verify("x", "PBKDF2$abc$AAAA$BBBB"));
        Assert.False(PasswordHasher.Verify("x", ""));
        Assert.False(PasswordHasher.Verify("", PasswordHasher.Hash("x")));
    }

    [Fact]
    public void Verify_UnicodePassword_RoundTrips()
    {
        var hash = PasswordHasher.Hash("液压站@2026！");
        Assert.True(PasswordHasher.Verify("液压站@2026！", hash));
        Assert.False(PasswordHasher.Verify("液压站@2026", hash));
    }
}

public sealed class UserSessionPermissionTests
{
    private static UserSession Session(UserRole role) =>
        new("u", "U", role, DateTimeOffset.UtcNow);

    [Fact]
    public void Operator_CannotWriteThresholdsOrManageUsers()
    {
        var s = Session(UserRole.Operator);
        Assert.True(s.HasPermission(Permission.View));
        Assert.True(s.HasPermission(Permission.AcknowledgeAlarm));
        Assert.True(s.HasPermission(Permission.Export));
        Assert.False(s.HasPermission(Permission.WriteThresholds));
        Assert.False(s.HasPermission(Permission.Archive));
        Assert.False(s.HasPermission(Permission.ManageUsers));
    }

    [Fact]
    public void Engineer_CanWriteThresholdsButNotManageUsers()
    {
        var s = Session(UserRole.Engineer);
        Assert.True(s.HasPermission(Permission.WriteThresholds));
        Assert.True(s.HasPermission(Permission.Archive));
        Assert.False(s.HasPermission(Permission.ManageUsers));
    }

    [Fact]
    public void Admin_HasAllPermissions()
    {
        var s = Session(UserRole.Admin);
        foreach (Permission p in Enum.GetValues<Permission>())
        {
            Assert.True(s.HasPermission(p), $"Admin 应拥有 {p}");
        }
    }

    [Fact]
    public void RequirePermission_Insufficient_Throws()
    {
        var s = Session(UserRole.Operator);
        Assert.Throws<UnauthorizedAccessException>(() => s.RequirePermission(Permission.WriteThresholds));
        Assert.Throws<UnauthorizedAccessException>(() => AuthService.Require(null, Permission.View));
    }
}
