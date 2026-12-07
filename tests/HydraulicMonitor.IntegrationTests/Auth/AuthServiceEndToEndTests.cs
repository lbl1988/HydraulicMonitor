using HydraulicMonitor.Application.Auth;
using HydraulicMonitor.Contracts.Auth;
using HydraulicMonitor.Infrastructure.Database;
using HydraulicMonitor.Infrastructure.Repositories;
using Serilog;

namespace HydraulicMonitor.IntegrationTests.Auth;

/// <summary>可控时钟，用于测试锁定过期。</summary>
internal sealed class FakeTimeProvider : TimeProvider
{
    private DateTimeOffset _now;

    public FakeTimeProvider(DateTimeOffset start) => _now = start;

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan dt) => _now += dt;
}

/// <summary>
/// AuthService + SqliteAppUserRepository + SQLite 内存库端到端测试。
/// </summary>
public sealed class AuthServiceEndToEndTests : IAsyncLifetime
{
    private SqliteDatabase _db = null!;
    private SqliteAppUserRepository _userRepo = null!;
    private SqliteAuditLogRepository _auditRepo = null!;
    private AuthService _auth = null!;
    private FakeTimeProvider _time = null!;

    private static readonly DateTimeOffset T0 = new(2026, 12, 7, 8, 0, 0, TimeSpan.Zero);

    public async Task InitializeAsync()
    {
        _db = new SqliteDatabase(SqliteDatabase.InMemoryPath);
        await _db.InitializeAsync();
        _userRepo = new SqliteAppUserRepository(_db);
        _auditRepo = new SqliteAuditLogRepository(_db);
        _time = new FakeTimeProvider(T0);
        var log = new LoggerConfiguration().CreateLogger();
        _auth = new AuthService(_userRepo, _auditRepo, log, _time);

        // 预置两个账号
        await SeedUserAsync("engineer", "工程师", "pass123", UserRole.Engineer);
        await SeedUserAsync("disabled", "已禁用", "pass123", UserRole.Operator, isEnabled: false);
    }

    public async Task DisposeAsync()
    {
        if (_db is not null) await _db.DisposeAsync();
    }

    private async Task SeedUserAsync(
        string userName,
        string displayName,
        string password,
        UserRole role,
        bool isEnabled = true)
    {
        await _userRepo.InsertAsync(new AppUser(
            Id: 0,
            UserName: userName,
            DisplayName: displayName,
            PasswordHash: PasswordHasher.Hash(password),
            Role: role,
            IsEnabled: isEnabled,
            FailedCount: 0,
            LockedUntil: null,
            CreatedAt: T0,
            LastLoginAt: null));
    }

    // ----------------------------------------------------------------
    // 登录成功
    // ----------------------------------------------------------------

    [Fact]
    public async Task Login_Success_ReturnsSessionAndWritesAudit()
    {
        var result = await _auth.LoginAsync("engineer", "pass123");

        Assert.True(result.Succeeded);
        Assert.NotNull(result.Session);
        Assert.Equal("engineer", result.Session!.UserName);
        Assert.Equal(UserRole.Engineer, result.Session.Role);

        // 仓储层：FailedCount 清零、LastLoginAt 写入
        var user = await _userRepo.FindByUserNameAsync("engineer");
        Assert.NotNull(user);
        Assert.Equal(0, user!.FailedCount);
        Assert.Null(user.LockedUntil);
        Assert.Equal(T0, user.LastLoginAt);

        // 审计日志
        var audit = await _auditRepo.QueryRangeAsync(T0.AddMinutes(-1), T0.AddMinutes(1));
        Assert.Contains(audit, a => a.Action == "LoginSuccess" && a.UserName == "engineer");
    }

    [Fact]
    public async Task Login_WrongPassword_IncrementsFailedCount()
    {
        var r1 = await _auth.LoginAsync("engineer", "wrong");
        Assert.Equal(AuthOutcome.InvalidCredentials, r1.Outcome);
        Assert.Equal(1, r1.FailedCount);

        var r2 = await _auth.LoginAsync("engineer", "wrong");
        Assert.Equal(2, r2.FailedCount);

        var user = await _userRepo.FindByUserNameAsync("engineer");
        Assert.Equal(2, user!.FailedCount);
        Assert.Null(user.LockedUntil);

        var audit = await _auditRepo.QueryRangeAsync(T0.AddMinutes(-1), T0.AddMinutes(1));
        Assert.Equal(2, audit.Count(a => a.Action == "LoginFail"));
    }

    [Fact]
    public async Task Login_UnknownUser_ReturnsInvalidCredentials()
    {
        var result = await _auth.LoginAsync("nobody", "whatever");
        Assert.Equal(AuthOutcome.InvalidCredentials, result.Outcome);
    }

    [Fact]
    public async Task Login_DisabledUser_Rejected()
    {
        var result = await _auth.LoginAsync("disabled", "pass123");
        Assert.Equal(AuthOutcome.Disabled, result.Outcome);
    }

    // ----------------------------------------------------------------
    // 锁定
    // ----------------------------------------------------------------

    [Fact]
    public async Task Login_FiveFailures_LocksAccountForFiveMinutes()
    {
        for (var i = 1; i <= 4; i++)
        {
            var r = await _auth.LoginAsync("engineer", "wrong");
            Assert.Equal(AuthOutcome.InvalidCredentials, r.Outcome);
            Assert.Equal(i, r.FailedCount);
        }

        // 第 5 次失败 → 锁定
        var r5 = await _auth.LoginAsync("engineer", "wrong");
        Assert.Equal(AuthOutcome.LockedOut, r5.Outcome);
        Assert.NotNull(r5.LockedUntil);
        Assert.Equal(T0 + AuthService.LockDuration, r5.LockedUntil);

        var user = await _userRepo.FindByUserNameAsync("engineer");
        Assert.Equal(T0 + AuthService.LockDuration, user!.LockedUntil);
    }

    [Fact]
    public async Task Login_LockedAccount_RejectsEvenCorrectPassword()
    {
        // 先锁定
        for (var i = 0; i < 5; i++)
        {
            await _auth.LoginAsync("engineer", "wrong");
        }

        // 锁定期间用正确密码也被拒
        var result = await _auth.LoginAsync("engineer", "pass123");
        Assert.Equal(AuthOutcome.LockedOut, result.Outcome);
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task Login_AfterLockExpires_CorrectPasswordSucceeds()
    {
        // 锁定
        for (var i = 0; i < 5; i++)
        {
            await _auth.LoginAsync("engineer", "wrong");
        }

        // 时间推进 6 分钟（超过锁定期）
        _time.Advance(TimeSpan.FromMinutes(6));

        var result = await _auth.LoginAsync("engineer", "pass123");
        Assert.True(result.Succeeded);
        Assert.NotNull(result.Session);

        var user = await _userRepo.FindByUserNameAsync("engineer");
        Assert.Equal(0, user!.FailedCount);
        Assert.Null(user.LockedUntil);
    }
}

/// <summary>
/// UserManagementService 端到端测试（管理员操作 + 权限边界）。
/// </summary>
public sealed class UserManagementEndToEndTests : IAsyncLifetime
{
    private SqliteDatabase _db = null!;
    private SqliteAppUserRepository _userRepo = null!;
    private SqliteAuditLogRepository _auditRepo = null!;
    private UserManagementService _svc = null!;
    private FakeTimeProvider _time = null!;

    private static readonly DateTimeOffset T0 = new(2026, 12, 7, 8, 0, 0, TimeSpan.Zero);
    private static readonly UserSession Admin = new("admin", "管理员", UserRole.Admin, T0);
    private static readonly UserSession Engineer = new("eng", "工程师", UserRole.Engineer, T0);

    public async Task InitializeAsync()
    {
        _db = new SqliteDatabase(SqliteDatabase.InMemoryPath);
        await _db.InitializeAsync();
        _userRepo = new SqliteAppUserRepository(_db);
        _auditRepo = new SqliteAuditLogRepository(_db);
        _time = new FakeTimeProvider(T0);
        var log = new LoggerConfiguration().CreateLogger();
        _svc = new UserManagementService(_userRepo, _auditRepo, log, _time);
    }

    public async Task DisposeAsync()
    {
        if (_db is not null) await _db.DisposeAsync();
    }

    [Fact]
    public async Task NonAdmin_CannotCreateUser()
    {
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            _svc.CreateUserAsync(Engineer, "u1", "U1", "p", UserRole.Operator));
    }

    [Fact]
    public async Task CreateUser_SucceedsAndWritesAudit()
    {
        var id = await _svc.CreateUserAsync(Admin, "op1", "操作员1", "init123", UserRole.Operator);
        Assert.True(id > 0);

        var user = await _userRepo.FindByUserNameAsync("op1");
        Assert.NotNull(user);
        Assert.Equal("操作员1", user!.DisplayName);
        Assert.Equal(UserRole.Operator, user.Role);
        Assert.True(user.IsEnabled);
        Assert.True(PasswordHasher.Verify("init123", user.PasswordHash));

        var audit = await _auditRepo.QueryRangeAsync(T0.AddMinutes(-1), T0.AddMinutes(1));
        Assert.Contains(audit, a => a.Action == "UserCreate" && a.UserName == "admin");
    }

    [Fact]
    public async Task CreateUser_DuplicateUserName_Throws()
    {
        await _svc.CreateUserAsync(Admin, "op1", "操作员1", "init123", UserRole.Operator);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _svc.CreateUserAsync(Admin, "op1", "操作员1", "init123", UserRole.Operator));
    }

    [Fact]
    public async Task ResetPassword_NewPasswordWorksAndClearsLock()
    {
        await _svc.CreateUserAsync(Admin, "op1", "操作员1", "init123", UserRole.Operator);

        // 模拟账号被锁
        await _userRepo.RecordLoginFailureAsync("op1", 5, T0.AddMinutes(5));

        await _svc.ResetPasswordAsync(Admin, "op1", "newpass456");

        var user = await _userRepo.FindByUserNameAsync("op1");
        Assert.Equal(0, user!.FailedCount);
        Assert.Null(user.LockedUntil);
        Assert.True(PasswordHasher.Verify("newpass456", user.PasswordHash));
        Assert.False(PasswordHasher.Verify("init123", user.PasswordHash));

        var audit = await _auditRepo.QueryRangeAsync(T0.AddMinutes(-1), T0.AddMinutes(1));
        Assert.Contains(audit, a => a.Action == "UserResetPassword");
    }

    [Fact]
    public async Task UpdateProfile_DisableUser_Works()
    {
        await _svc.CreateUserAsync(Admin, "op1", "操作员1", "init123", UserRole.Operator);
        await _svc.UpdateProfileAsync(Admin, "op1", "操作员1", UserRole.Operator, isEnabled: false);

        var user = await _userRepo.FindByUserNameAsync("op1");
        Assert.False(user!.IsEnabled);
    }

    [Fact]
    public async Task DeleteUser_RemovesRecord()
    {
        await _svc.CreateUserAsync(Admin, "op1", "操作员1", "init123", UserRole.Operator);
        await _svc.DeleteUserAsync(Admin, "op1");

        var user = await _userRepo.FindByUserNameAsync("op1");
        Assert.Null(user);
    }

    [Fact]
    public async Task Admin_CannotDeleteSelf()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _svc.DeleteUserAsync(Admin, "admin"));
    }

    [Fact]
    public async Task ListUsers_ReturnsAllSeeded()
    {
        await _svc.CreateUserAsync(Admin, "op1", "操作员1", "init123", UserRole.Operator);
        await _svc.CreateUserAsync(Admin, "op2", "操作员2", "init123", UserRole.Engineer);

        var list = await _svc.ListUsersAsync(Admin);
        Assert.Equal(2, list.Count);
    }
}
