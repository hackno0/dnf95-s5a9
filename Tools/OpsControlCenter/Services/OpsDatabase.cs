using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace OpsControlCenter.Services;

public sealed record AdminUserRow(string Username, long CreatedAt);
public sealed record RegisterPolicy(
    string Mode, // open | invite | closed
    int MaxPerIp,
    bool BonusEnabled,
    int BonusPoints,
    string BonusCurrency,
    bool MultiOpenEnabled);

public sealed record InviteCodeRow(
    string Code, int MaxUses, int UsedCount, int RewardCera, int RewardItemId, int RewardItemQty,
    string Note, bool Disabled, long CreatedAt);

public sealed record CdkCampaignRow(
    long Id, string Name, string Mode, string? WordCode, int MaxPerAccount, int MaxTotal,
    long? ExpiresAt, uint Gold, int Cera, int TokenCera, string ItemsJson, bool Enabled, long CreatedAt, int RedeemedCount,
    int PrivilegeDays = 0);

public sealed record AccountLoginInfo(string Account, string LastIp, long LastLoginAt);
public sealed record MailTemplateRow(long Id, string Name, string Title, string Body, uint Gold, string ItemsJson, long CreatedAt);
public sealed record MailHistoryRow(long Id, string Operator, string TargetDesc, string Title, string Body, uint Gold, string ItemsJson, string Status, long CreatedAt);
public sealed record ActivityScheduleRow(
    long Id, string Name, string ActivityType, string Mode, long StartAt, long EndAt,
    string WeekdaysJson, string DailyTime, string Eligibility, string MailTitle, string MailBody,
    uint Gold, string ItemsJson, string ParamsJson, bool Enabled, string State, long? LastRunAt, long CreatedAt);
public sealed record ActivityRunRow(long Id, long ScheduleId, string ScheduleName, string ActivityType, string Summary, bool Ok, long CreatedAt);

public sealed record CdkCodeRow(string Code, long CampaignId, string? UsedByAccount, string? UsedCharacter, long? UsedAt);

public sealed record CdkRedemptionRow(
    long Id, long CampaignId, string CampaignName, string Code, string Account, string CharacterName,
    string DeliveryStatus, string DeliveryDetail, long CreatedAt);

public sealed record BanRow(
    long Id, string TargetType, string TargetValue, string Reason, long? ExpiresAt, string CreatedBy, long CreatedAt, long? RevokedAt);

public sealed record PrivilegeAccountRow(string Account, long GrantedAt, long? ExpiresAt, string Note);

public sealed record AbyssRankingRow(
    int Rank, string WeekKey, int CharacterId, string CharacterName, string Account, int Epics, int CeraRewarded, string LastItemName, long UpdatedAt, int Runs = 0, double AverageDrop = 0);

public sealed record AuditLogRow(long Id, long Utc, string Operator, string Action, string Target, string Detail, bool Ok);

public sealed record LauncherNoticeRow(long Id, string Title, string Content, string Category, bool Pinned, long CreatedAt);

public sealed record OpsUpdateTaskRow(long Id, long CreatedAt, string TargetVersion, string Kind, bool Ok, string Detail);

public sealed record BackupPolicyVersionRow(int Version, bool Enabled, int IntervalHours, int KeepCount, string PublishedBy, long PublishedAt);

public sealed record DungeonRunReviewRow(string RunKey, string Status, string Note, string Reviewer, int Revision, long UpdatedAt);

public sealed record FruitSpinRow(
    long Id, long Utc, string DayKey, string WeekKey, string Account, string CharacterName,
    string BetsJson, int TotalBet, int TotalWin, int NetWin, int CeraPerPoint,
    int LandingIndex, string BonusType, string BonusLabel, string HitsJson, int MaxMult, bool IsJackpot, string JackpotText);

public sealed record FruitLeaderRow(
    int Rank, string CharacterName, string Account, long TotalBet, long TotalWin, long NetWin, int Spins);

public sealed record FruitJackpotRow(
    long Id, long Utc, string CharacterName, string Account, int TotalWin, int NetWin, int MaxMult, string BonusLabel, string Text);

public sealed record FruitStatsSummary(
    int TodaySpins, long TodayBetPoints, long TodayWinPoints, long TodayCeraNet,
    int TotalSpins, long TotalBetPoints, long TotalWinPoints, long TotalCeraNet);

public sealed class OpsDatabase
{
    private readonly string connectionString;
    private readonly object writeLock = new();
    private readonly Dictionary<string, (int Fails, DateTimeOffset LockUntil)> loginFailures = new(StringComparer.OrdinalIgnoreCase);

    public string DbPath { get; }

    public OpsDatabase(string opsDataDir)
    {
        Directory.CreateDirectory(opsDataDir);
        DbPath = Path.Combine(opsDataDir, "ops.db");
        connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared
        }.ToString();
        InitializeSchema();
    }

    private SqliteConnection Open()
    {
        var conn = new SqliteConnection(connectionString);
        conn.Open();
        using var pragma = conn.CreateCommand();
        pragma.CommandText = "PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA busy_timeout=5000;";
        pragma.ExecuteNonQuery();
        return conn;
    }

    private void InitializeSchema()
    {
        lock (writeLock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE IF NOT EXISTS admin_users(
                    username TEXT PRIMARY KEY,
                    password_hash TEXT NOT NULL,
                    password_salt TEXT NOT NULL,
                    created_at INTEGER NOT NULL
                );
                CREATE TABLE IF NOT EXISTS admin_sessions(
                    token TEXT PRIMARY KEY,
                    username TEXT NOT NULL,
                    expires_at INTEGER NOT NULL,
                    created_at INTEGER NOT NULL
                );
                CREATE TABLE IF NOT EXISTS ops_kv(
                    key TEXT PRIMARY KEY,
                    value TEXT NOT NULL,
                    updated_at INTEGER NOT NULL
                );
                CREATE TABLE IF NOT EXISTS launcher_notices(
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    title TEXT NOT NULL,
                    content TEXT NOT NULL,
                    category TEXT NOT NULL DEFAULT 'notice',
                    pinned INTEGER NOT NULL DEFAULT 0,
                    created_at INTEGER NOT NULL
                );
                CREATE TABLE IF NOT EXISTS register_ip_log(
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    account TEXT NOT NULL UNIQUE,
                    ip TEXT NOT NULL,
                    invite_code TEXT,
                    created_at INTEGER NOT NULL
                );
                CREATE INDEX IF NOT EXISTS idx_reg_ip ON register_ip_log(ip);
                CREATE TABLE IF NOT EXISTS register_bonus_ledger(
                    account TEXT PRIMARY KEY,
                    status TEXT NOT NULL,
                    points INTEGER NOT NULL,
                    currency TEXT NOT NULL,
                    character_name TEXT,
                    granted_at INTEGER,
                    created_at INTEGER NOT NULL
                );
                CREATE TABLE IF NOT EXISTS invite_codes(
                    code TEXT PRIMARY KEY,
                    max_uses INTEGER NOT NULL DEFAULT 1,
                    used_count INTEGER NOT NULL DEFAULT 0,
                    reward_cera INTEGER NOT NULL DEFAULT 0,
                    reward_item_id INTEGER NOT NULL DEFAULT 0,
                    reward_item_qty INTEGER NOT NULL DEFAULT 0,
                    note TEXT NOT NULL DEFAULT '',
                    disabled INTEGER NOT NULL DEFAULT 0,
                    created_at INTEGER NOT NULL
                );
                CREATE TABLE IF NOT EXISTS invite_redemptions(
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    code TEXT NOT NULL,
                    account TEXT NOT NULL,
                    ip TEXT NOT NULL,
                    created_at INTEGER NOT NULL
                );
                CREATE TABLE IF NOT EXISTS cdk_campaigns(
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    name TEXT NOT NULL,
                    mode TEXT NOT NULL,
                    word_code TEXT UNIQUE,
                    max_per_account INTEGER NOT NULL DEFAULT 1,
                    max_total INTEGER NOT NULL DEFAULT 0,
                    expires_at INTEGER,
                    gold INTEGER NOT NULL DEFAULT 0,
                    cera INTEGER NOT NULL DEFAULT 0,
                    token_cera INTEGER NOT NULL DEFAULT 0,
                    items_json TEXT NOT NULL DEFAULT '[]',
                    enabled INTEGER NOT NULL DEFAULT 1,
                    created_at INTEGER NOT NULL
                );
                CREATE TABLE IF NOT EXISTS cdk_codes(
                    code TEXT PRIMARY KEY,
                    campaign_id INTEGER NOT NULL,
                    used_by_account TEXT,
                    used_character TEXT,
                    used_at INTEGER
                );
                CREATE INDEX IF NOT EXISTS idx_cdk_campaign ON cdk_codes(campaign_id);
                CREATE TABLE IF NOT EXISTS cdk_redemptions(
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    campaign_id INTEGER NOT NULL,
                    code TEXT NOT NULL,
                    account TEXT NOT NULL,
                    character_name TEXT NOT NULL,
                    delivery_status TEXT NOT NULL,
                    delivery_detail TEXT NOT NULL DEFAULT '',
                    created_at INTEGER NOT NULL
                );
                CREATE INDEX IF NOT EXISTS idx_cdk_redemptions_acct ON cdk_redemptions(campaign_id, account);
                CREATE TABLE IF NOT EXISTS player_bans(
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    target_type TEXT NOT NULL,
                    target_value TEXT NOT NULL,
                    reason TEXT NOT NULL DEFAULT '',
                    expires_at INTEGER,
                    created_by TEXT NOT NULL,
                    created_at INTEGER NOT NULL,
                    revoked_at INTEGER
                );
                CREATE INDEX IF NOT EXISTS idx_bans_lookup ON player_bans(target_type, target_value);
                CREATE TABLE IF NOT EXISTS privilege_card_accounts(
                    account TEXT PRIMARY KEY,
                    granted_at INTEGER NOT NULL,
                    expires_at INTEGER,
                    note TEXT NOT NULL DEFAULT ''
                );
                CREATE TABLE IF NOT EXISTS privilege_daily_claims(
                    account TEXT NOT NULL,
                    service_day INTEGER NOT NULL,
                    character_name TEXT NOT NULL,
                    gold INTEGER NOT NULL,
                    cera INTEGER NOT NULL,
                    items_json TEXT NOT NULL,
                    claimed_at INTEGER NOT NULL,
                    PRIMARY KEY(account, service_day)
                );
                CREATE TABLE IF NOT EXISTS legacy_bcrypt_accounts(
                    account TEXT PRIMARY KEY,
                    bcrypt_hash TEXT NOT NULL,
                    migrated_at INTEGER
                );
                CREATE TABLE IF NOT EXISTS abyss_ranking_totals(
                    week_key TEXT NOT NULL,
                    character_id INTEGER NOT NULL,
                    character_name TEXT NOT NULL,
                    account TEXT NOT NULL,
                    epics INTEGER NOT NULL DEFAULT 0,
                    cera_rewarded INTEGER NOT NULL DEFAULT 0,
                    last_item_name TEXT NOT NULL DEFAULT '',
                    updated_at INTEGER NOT NULL,
                    PRIMARY KEY(week_key, character_id)
                );
                CREATE TABLE IF NOT EXISTS ops_audit_log(
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    utc INTEGER NOT NULL,
                    operator TEXT NOT NULL,
                    action TEXT NOT NULL,
                    target TEXT NOT NULL,
                    detail TEXT NOT NULL,
                    ok INTEGER NOT NULL
                );
                CREATE TABLE IF NOT EXISTS account_login_log(
                    account TEXT PRIMARY KEY,
                    last_ip TEXT NOT NULL DEFAULT '',
                    last_login_at INTEGER NOT NULL DEFAULT 0
                );
                CREATE TABLE IF NOT EXISTS mail_templates(
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    name TEXT NOT NULL,
                    title TEXT NOT NULL,
                    body TEXT NOT NULL,
                    gold INTEGER NOT NULL DEFAULT 0,
                    items_json TEXT NOT NULL DEFAULT '[]',
                    created_at INTEGER NOT NULL
                );
                CREATE TABLE IF NOT EXISTS mail_send_history(
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    operator TEXT NOT NULL,
                    target_desc TEXT NOT NULL,
                    title TEXT NOT NULL,
                    body TEXT NOT NULL,
                    gold INTEGER NOT NULL DEFAULT 0,
                    items_json TEXT NOT NULL DEFAULT '[]',
                    status TEXT NOT NULL,
                    created_at INTEGER NOT NULL
                );
                CREATE TABLE IF NOT EXISTS activity_schedules(
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    name TEXT NOT NULL,
                    activity_type TEXT NOT NULL,
                    mode TEXT NOT NULL DEFAULT 'range',
                    start_at INTEGER NOT NULL DEFAULT 0,
                    end_at INTEGER NOT NULL DEFAULT 0,
                    weekdays_json TEXT NOT NULL DEFAULT '[0,1,2,3,4,5,6]',
                    daily_time TEXT NOT NULL DEFAULT '20:00',
                    eligibility TEXT NOT NULL DEFAULT 'per_char_daily_online',
                    mail_title TEXT NOT NULL DEFAULT '每日在线奖励',
                    mail_body TEXT NOT NULL DEFAULT '感谢您的支持，祝您游戏愉快！',
                    gold INTEGER NOT NULL DEFAULT 0,
                    items_json TEXT NOT NULL DEFAULT '[]',
                    params_json TEXT NOT NULL DEFAULT '{}',
                    enabled INTEGER NOT NULL DEFAULT 1,
                    state TEXT NOT NULL DEFAULT 'pending',
                    last_run_at INTEGER,
                    created_at INTEGER NOT NULL
                );
                CREATE TABLE IF NOT EXISTS activity_runs(
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    schedule_id INTEGER NOT NULL,
                    schedule_name TEXT NOT NULL,
                    activity_type TEXT NOT NULL,
                    summary TEXT NOT NULL,
                    ok INTEGER NOT NULL,
                    created_at INTEGER NOT NULL
                );
                CREATE TABLE IF NOT EXISTS ops_update_tasks(
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    created_at INTEGER NOT NULL,
                    target_version TEXT NOT NULL,
                    kind TEXT NOT NULL DEFAULT 'server',
                    ok INTEGER NOT NULL DEFAULT 1,
                    detail TEXT NOT NULL DEFAULT ''
                );
                CREATE TABLE IF NOT EXISTS backup_policy_versions(
                    version INTEGER PRIMARY KEY AUTOINCREMENT,
                    enabled INTEGER NOT NULL,
                    interval_hours INTEGER NOT NULL,
                    keep_count INTEGER NOT NULL,
                    published_by TEXT NOT NULL,
                    published_at INTEGER NOT NULL
                );
                CREATE TABLE IF NOT EXISTS dungeon_run_reviews(
                    run_key TEXT PRIMARY KEY,
                    status TEXT NOT NULL DEFAULT 'pending',
                    note TEXT NOT NULL DEFAULT '',
                    reviewer TEXT NOT NULL DEFAULT '',
                    revision INTEGER NOT NULL DEFAULT 1,
                    updated_at INTEGER NOT NULL
                );
                CREATE TABLE IF NOT EXISTS fruit_machine_spins(
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    utc INTEGER NOT NULL,
                    day_key TEXT NOT NULL,
                    week_key TEXT NOT NULL,
                    account TEXT NOT NULL,
                    character_name TEXT NOT NULL,
                    bets_json TEXT NOT NULL,
                    total_bet INTEGER NOT NULL,
                    total_win INTEGER NOT NULL,
                    net_win INTEGER NOT NULL,
                    cera_per_point INTEGER NOT NULL,
                    landing_index INTEGER NOT NULL,
                    bonus_type TEXT NOT NULL DEFAULT '',
                    bonus_label TEXT NOT NULL DEFAULT '',
                    hits_json TEXT NOT NULL DEFAULT '[]',
                    max_mult INTEGER NOT NULL DEFAULT 0,
                    is_jackpot INTEGER NOT NULL DEFAULT 0,
                    jackpot_text TEXT NOT NULL DEFAULT ''
                );
                CREATE INDEX IF NOT EXISTS idx_fruit_day ON fruit_machine_spins(day_key);
                CREATE INDEX IF NOT EXISTS idx_fruit_week ON fruit_machine_spins(week_key);
                CREATE INDEX IF NOT EXISTS idx_fruit_acct_day ON fruit_machine_spins(account, day_key);
                CREATE INDEX IF NOT EXISTS idx_fruit_jackpot ON fruit_machine_spins(is_jackpot, id DESC);
                """;
            cmd.ExecuteNonQuery();

            // 兼容旧库平滑迁移：为 cdk_campaigns 补齐 privilege_days 列
            try
            {
                using var alter = conn.CreateCommand();
                alter.CommandText = "ALTER TABLE cdk_campaigns ADD COLUMN privilege_days INTEGER NOT NULL DEFAULT 0";
                alter.ExecuteNonQuery();
            }
            catch (SqliteException) { /* 列已存在 */ }

            // 兼容旧库平滑迁移：为 abyss_ranking_totals 补齐 runs 列（深渊次数）
            try
            {
                using var alterRuns = conn.CreateCommand();
                alterRuns.CommandText = "ALTER TABLE abyss_ranking_totals ADD COLUMN runs INTEGER NOT NULL DEFAULT 0";
                alterRuns.ExecuteNonQuery();
            }
            catch (SqliteException) { /* 列已存在 */ }

            // 默认注册策略（严格对齐 90 live_ops_settings_20261201.json）
            if (GetKvRaw(conn, "register_policy") is null)
            {
                var def = new RegisterPolicy("open", 1, true, 1000, "cera", false);
                SetKvRaw(conn, "register_policy", JsonSerializer.Serialize(def, OpsControlOptions.Json));
            }
            if (GetKvRaw(conn, "gm_pairing_code") is null)
            {
                SetKvRaw(conn, "gm_pairing_code", GeneratePairingCodeString());
                SetKvRaw(conn, "gm_pairing_enabled", "1");
            }
            cmd.CommandText = "SELECT COUNT(*) FROM ops_update_tasks";
            if ((long)cmd.ExecuteScalar()! == 0)
            {
                cmd.CommandText = "INSERT INTO ops_update_tasks(created_at,target_version,kind,ok,detail) VALUES($now,'v50 / 2.2.7-fusion-r1','server',1,'DNF95 融合端初始化完成（含龙袍 1~4 期完整特效与旗舰启动器 v50）')";
                cmd.Parameters.Clear();
                cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                cmd.ExecuteNonQuery();
            }
            // 默认公告
            cmd.CommandText = "SELECT COUNT(*) FROM launcher_notices";
            if ((long)cmd.ExecuteScalar()! == 0)
            {
                cmd.CommandText = "INSERT INTO launcher_notices(title,content,category,pinned,created_at) VALUES($t,$c,'notice',1,$now)";
                cmd.Parameters.Clear();
                cmd.Parameters.AddWithValue("$t", "欢迎来到 轮回 95 融合服");
                cmd.Parameters.AddWithValue("$c", "已完整融合 90 端核心玩法（在线满勤奖励、305 异界徽章、6 档代币券、赛丽亚副职包、188/328 疲劳与深渊福利）与 95JP 2.2.7 全部 95 级内容！");
                cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                cmd.ExecuteNonQuery();
            }
            // 启动恢复上次未完成的注册新手礼预占状态，避免进程异常中断导致玩家永久卡 claiming。
            cmd.CommandText = "UPDATE register_bonus_ledger SET status='pending', character_name='' WHERE status='claiming' AND (granted_at IS NULL OR granted_at=0)";
            cmd.Parameters.Clear();
            cmd.ExecuteNonQuery();
        }
    }

    // =========================================================================
    // Admin Auth & Lockout
    // =========================================================================
    public (bool Created, string? InitialPassword) EnsureDefaultAdmin()
    {
        lock (writeLock)
        {
            using var conn = Open();
            using var chk = conn.CreateCommand();
            chk.CommandText = "SELECT COUNT(*) FROM admin_users";
            if ((long)chk.ExecuteScalar()! > 0) return (false, null);

            string initPwd = Environment.GetEnvironmentVariable("OPS_ADMIN_PASSWORD") ?? "Admin@95S5A9";
            CreateOrUpdateAdminCore(conn, "admin", initPwd);
            return (true, initPwd);
        }
    }

    private static (string Hash, string Salt) HashPassword(string password)
    {
        byte[] salt = RandomNumberGenerator.GetBytes(16);
        byte[] hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, 120_000, HashAlgorithmName.SHA256, 32);
        return (Convert.ToHexString(hash), Convert.ToHexString(salt));
    }

    private static bool VerifyPassword(string password, string hexHash, string hexSalt)
    {
        byte[] salt = Convert.FromHexString(hexSalt);
        byte[] expected = Convert.FromHexString(hexHash);
        byte[] actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, 120_000, HashAlgorithmName.SHA256, 32);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }

    private static void CreateOrUpdateAdminCore(SqliteConnection conn, string username, string password)
    {
        var (hash, salt) = HashPassword(password);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO admin_users(username,password_hash,password_salt,created_at)
            VALUES($u,$h,$s,$now)
            ON CONFLICT(username) DO UPDATE SET password_hash=excluded.password_hash, password_salt=excluded.password_salt
            """;
        cmd.Parameters.AddWithValue("$u", username);
        cmd.Parameters.AddWithValue("$h", hash);
        cmd.Parameters.AddWithValue("$s", salt);
        cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        cmd.ExecuteNonQuery();
    }

    public (bool Ok, string? Token, string? Error) AdminLogin(string username, string password, string clientIp)
    {
        lock (writeLock)
        {
            string lockKey = $"{clientIp}:{username}";
            if (loginFailures.TryGetValue(lockKey, out var state) && state.LockUntil > DateTimeOffset.UtcNow)
                return (false, null, "登录失败次数过多，请 10 分钟后再试");

            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT password_hash, password_salt FROM admin_users WHERE username=$u";
            cmd.Parameters.AddWithValue("$u", username);
            using var reader = cmd.ExecuteReader();
            bool valid = reader.Read() && VerifyPassword(password, reader.GetString(0), reader.GetString(1));
            reader.Close();

            if (!valid)
            {
                int fails = (loginFailures.TryGetValue(lockKey, out var prev) ? prev.Fails : 0) + 1;
                var until = fails >= 5 ? DateTimeOffset.UtcNow.AddMinutes(10) : DateTimeOffset.MinValue;
                loginFailures[lockKey] = (fails, until);
                return (false, null, fails >= 5 ? "连续失败 5 次，已锁定 10 分钟" : $"用户名或密码错误（剩余尝试 {5 - fails} 次）");
            }

            loginFailures.Remove(lockKey);
            string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            long exp = DateTimeOffset.UtcNow.AddHours(12).ToUnixTimeSeconds();
            using var ins = conn.CreateCommand();
            ins.CommandText = "INSERT INTO admin_sessions(token,username,expires_at,created_at) VALUES($t,$u,$e,$now)";
            ins.Parameters.AddWithValue("$t", token);
            ins.Parameters.AddWithValue("$u", username);
            ins.Parameters.AddWithValue("$e", exp);
            ins.Parameters.AddWithValue("$now", now);
            ins.ExecuteNonQuery();
            return (true, token, null);
        }
    }

    public string? ValidateAdminToken(string? token)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT username, expires_at FROM admin_sessions WHERE token=$t";
        cmd.Parameters.AddWithValue("$t", token);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;
        if (r.GetInt64(1) < DateTimeOffset.UtcNow.ToUnixTimeSeconds()) return null;
        return r.GetString(0);
    }

    public void LogoutAdmin(string token)
    {
        lock (writeLock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM admin_sessions WHERE token=$t";
            cmd.Parameters.AddWithValue("$t", token);
            cmd.ExecuteNonQuery();
        }
    }

    public bool ChangeAdminPassword(string username, string oldPwd, string newPwd, out string error)
    {
        error = "";
        if (newPwd.Length < 6) { error = "新密码长度至少 6 位"; return false; }
        lock (writeLock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT password_hash, password_salt FROM admin_users WHERE username=$u";
            cmd.Parameters.AddWithValue("$u", username);
            using var r = cmd.ExecuteReader();
            if (!r.Read() || !VerifyPassword(oldPwd, r.GetString(0), r.GetString(1)))
            {
                error = "旧密码不正确";
                return false;
            }
            r.Close();
            CreateOrUpdateAdminCore(conn, username, newPwd);
            return true;
        }
    }

    // =========================================================================
    // KV & Registration Policy & Notices
    // =========================================================================
    private static string? GetKvRaw(SqliteConnection conn, string key)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT value FROM ops_kv WHERE key=$k";
        cmd.Parameters.AddWithValue("$k", key);
        return cmd.ExecuteScalar() as string;
    }

    private static void SetKvRaw(SqliteConnection conn, string key, string value)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO ops_kv(key,value,updated_at) VALUES($k,$v,$now)
            ON CONFLICT(key) DO UPDATE SET value=excluded.value, updated_at=excluded.updated_at
            """;
        cmd.Parameters.AddWithValue("$k", key);
        cmd.Parameters.AddWithValue("$v", value);
        cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        cmd.ExecuteNonQuery();
    }

    public RegisterPolicy GetRegisterPolicy()
    {
        using var conn = Open();
        string? raw = GetKvRaw(conn, "register_policy");
        return raw is null
            ? new RegisterPolicy("open", 1, true, 1000, "cera", false)
            : JsonSerializer.Deserialize<RegisterPolicy>(raw, OpsControlOptions.Json) ?? new("open", 1, true, 1000, "cera", false);
    }

    public void SaveRegisterPolicy(RegisterPolicy policy)
    {
        lock (writeLock)
        {
            using var conn = Open();
            SetKvRaw(conn, "register_policy", JsonSerializer.Serialize(policy, OpsControlOptions.Json));
        }
    }

    public List<LauncherNoticeRow> ListNotices()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id,title,content,category,pinned,created_at FROM launcher_notices ORDER BY pinned DESC, id DESC LIMIT 50";
        using var r = cmd.ExecuteReader();
        var list = new List<LauncherNoticeRow>();
        while (r.Read())
            list.Add(new(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetInt32(4) != 0, r.GetInt64(5)));
        return list;
    }

    public long AddNotice(string title, string content, string category, bool pinned)
    {
        lock (writeLock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "INSERT INTO launcher_notices(title,content,category,pinned,created_at) VALUES($t,$c,$cat,$p,$now); SELECT last_insert_rowid();";
            cmd.Parameters.AddWithValue("$t", title);
            cmd.Parameters.AddWithValue("$c", content);
            cmd.Parameters.AddWithValue("$cat", string.IsNullOrWhiteSpace(category) ? "notice" : category);
            cmd.Parameters.AddWithValue("$p", pinned ? 1 : 0);
            cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            return (long)cmd.ExecuteScalar()!;
        }
    }

    public void DeleteNotice(long id)
    {
        lock (writeLock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM launcher_notices WHERE id=$id";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
    }

    // =========================================================================
    // Registration IP Check & Bonus Ledger
    // =========================================================================
    public int CountRegistrationsByIp(string ip)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM register_ip_log WHERE ip=$ip";
        cmd.Parameters.AddWithValue("$ip", ip);
        return checked((int)(long)cmd.ExecuteScalar()!);
    }

    public void RecordRegistration(string account, string ip, string? inviteCode, RegisterPolicy policy)
    {
        lock (writeLock)
        {
            using var conn = Open();
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "INSERT OR IGNORE INTO register_ip_log(account,ip,invite_code,created_at) VALUES($a,$ip,$ic,$now)";
            cmd.Parameters.AddWithValue("$a", account);
            cmd.Parameters.AddWithValue("$ip", ip);
            cmd.Parameters.AddWithValue("$ic", (object?)inviteCode ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$now", now);
            cmd.ExecuteNonQuery();

            if (policy.BonusEnabled && policy.BonusPoints > 0)
            {
                using var bonus = conn.CreateCommand();
                bonus.CommandText = """
                    INSERT OR IGNORE INTO register_bonus_ledger(account,status,points,currency,created_at)
                    VALUES($a,'pending',$pts,$cur,$now)
                    """;
                bonus.Parameters.AddWithValue("$a", account);
                bonus.Parameters.AddWithValue("$pts", policy.BonusPoints);
                bonus.Parameters.AddWithValue("$cur", policy.BonusCurrency);
                bonus.Parameters.AddWithValue("$now", now);
                bonus.ExecuteNonQuery();
            }
        }
    }

    public (string Status, int Points, string Currency)? GetRegisterBonus(string account)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT status, points, currency FROM register_bonus_ledger WHERE account=$a";
        cmd.Parameters.AddWithValue("$a", account);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;
        return (r.GetString(0), r.GetInt32(1), r.GetString(2));
    }

    public bool TryReserveRegisterBonusClaim(string account, string characterName, out int points, out string currency)
    {
        points = 0;
        currency = "cera";
        lock (writeLock)
        {
            using var conn = Open();
            using var tx = conn.BeginTransaction();
            using var sel = conn.CreateCommand();
            sel.Transaction = tx;
            sel.CommandText = "SELECT points, currency FROM register_bonus_ledger WHERE account=$a AND status='pending'";
            sel.Parameters.AddWithValue("$a", account);
            using var r = sel.ExecuteReader();
            if (!r.Read()) return false;
            points = r.GetInt32(0);
            currency = r.GetString(1);
            r.Close();

            using var upd = conn.CreateCommand();
            upd.Transaction = tx;
            upd.CommandText = "UPDATE register_bonus_ledger SET status='claiming', character_name=$ch WHERE account=$a AND status='pending'";
            upd.Parameters.AddWithValue("$a", account);
            upd.Parameters.AddWithValue("$ch", characterName);
            if (upd.ExecuteNonQuery() != 1) return false;
            tx.Commit();
            return true;
        }
    }

    public void CompleteRegisterBonusClaim(string account, string characterName)
    {
        lock (writeLock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE register_bonus_ledger SET status='granted', character_name=$ch, granted_at=$now WHERE account=$a AND status='claiming'";
            cmd.Parameters.AddWithValue("$a", account);
            cmd.Parameters.AddWithValue("$ch", characterName);
            cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            cmd.ExecuteNonQuery();
        }
    }

    public void ReleaseRegisterBonusClaim(string account)
    {
        lock (writeLock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE register_bonus_ledger SET status='pending', character_name='' WHERE account=$a AND status='claiming'";
            cmd.Parameters.AddWithValue("$a", account);
            cmd.ExecuteNonQuery();
        }
    }

    public bool TryMarkRegisterBonusGranted(string account, string characterName)
    {
        lock (writeLock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE register_bonus_ledger SET status='granted', character_name=$ch, granted_at=$now WHERE account=$a AND status='pending'";
            cmd.Parameters.AddWithValue("$a", account);
            cmd.Parameters.AddWithValue("$ch", characterName);
            cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            return cmd.ExecuteNonQuery() == 1;
        }
    }

    // =========================================================================
    // Invite Codes
    // =========================================================================
    public List<InviteCodeRow> ListInvites()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT code,max_uses,used_count,reward_cera,reward_item_id,reward_item_qty,note,disabled,created_at FROM invite_codes ORDER BY created_at DESC LIMIT 500";
        using var r = cmd.ExecuteReader();
        var list = new List<InviteCodeRow>();
        while (r.Read())
            list.Add(new(r.GetString(0), r.GetInt32(1), r.GetInt32(2), r.GetInt32(3), r.GetInt32(4), r.GetInt32(5), r.GetString(6), r.GetInt32(7) != 0, r.GetInt64(8)));
        return list;
    }

    public List<string> CreateInvites(int count, int maxUses, int rewardCera, int rewardItemId, int rewardItemQty, string note, string? customCode)
    {
        var created = new List<string>();
        lock (writeLock)
        {
            using var conn = Open();
            using var tx = conn.BeginTransaction();
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            int n = !string.IsNullOrWhiteSpace(customCode) ? 1 : Math.Clamp(count, 1, 200);
            for (int i = 0; i < n; i++)
            {
                string code = !string.IsNullOrWhiteSpace(customCode)
                    ? customCode.Trim().ToUpperInvariant()
                    : "INV-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(4));
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT INTO invite_codes(code,max_uses,used_count,reward_cera,reward_item_id,reward_item_qty,note,disabled,created_at)
                    VALUES($c,$mu,0,$rc,$rid,$rq,$note,0,$now)
                    """;
                cmd.Parameters.AddWithValue("$c", code);
                cmd.Parameters.AddWithValue("$mu", Math.Max(1, maxUses));
                cmd.Parameters.AddWithValue("$rc", Math.Max(0, rewardCera));
                cmd.Parameters.AddWithValue("$rid", Math.Max(0, rewardItemId));
                cmd.Parameters.AddWithValue("$rq", Math.Max(0, rewardItemQty));
                cmd.Parameters.AddWithValue("$note", note ?? "");
                cmd.Parameters.AddWithValue("$now", now);
                cmd.ExecuteNonQuery();
                created.Add(code);
            }
            tx.Commit();
        }
        return created;
    }

    public void SetInviteDisabled(string code, bool disabled)
    {
        lock (writeLock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE invite_codes SET disabled=$d WHERE code=$c";
            cmd.Parameters.AddWithValue("$d", disabled ? 1 : 0);
            cmd.Parameters.AddWithValue("$c", code.Trim().ToUpperInvariant());
            cmd.ExecuteNonQuery();
        }
    }

    public bool TryValidateAndConsumeInvite(string code, string account, string ip, out InviteCodeRow? consumed, out string error)
    {
        consumed = null;
        error = "";
        string norm = code.Trim().ToUpperInvariant();
        lock (writeLock)
        {
            using var conn = Open();
            using var tx = conn.BeginTransaction();
            using var sel = conn.CreateCommand();
            sel.Transaction = tx;
            sel.CommandText = "SELECT code,max_uses,used_count,reward_cera,reward_item_id,reward_item_qty,note,disabled,created_at FROM invite_codes WHERE code=$c";
            sel.Parameters.AddWithValue("$c", norm);
            using var r = sel.ExecuteReader();
            if (!r.Read()) { error = "邀请码不存在"; return false; }
            var row = new InviteCodeRow(r.GetString(0), r.GetInt32(1), r.GetInt32(2), r.GetInt32(3), r.GetInt32(4), r.GetInt32(5), r.GetString(6), r.GetInt32(7) != 0, r.GetInt64(8));
            r.Close();
            if (row.Disabled) { error = "邀请码已禁用"; return false; }
            if (row.UsedCount >= row.MaxUses) { error = "邀请码使用次数已达上限"; return false; }

            using var upd = conn.CreateCommand();
            upd.Transaction = tx;
            upd.CommandText = "UPDATE invite_codes SET used_count=used_count+1 WHERE code=$c AND used_count < max_uses";
            upd.Parameters.AddWithValue("$c", norm);
            if (upd.ExecuteNonQuery() != 1) { error = "邀请码已被抢先使用"; return false; }

            using var log = conn.CreateCommand();
            log.Transaction = tx;
            log.CommandText = "INSERT INTO invite_redemptions(code,account,ip,created_at) VALUES($c,$a,$ip,$now)";
            log.Parameters.AddWithValue("$c", norm);
            log.Parameters.AddWithValue("$a", account);
            log.Parameters.AddWithValue("$ip", ip);
            log.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            log.ExecuteNonQuery();
            tx.Commit();
            consumed = row;
            return true;
        }
    }

    public void ReleaseConsumedInvite(string code)
    {
        string norm = code.Trim().ToUpperInvariant();
        lock (writeLock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE invite_codes SET used_count = MAX(0, used_count - 1) WHERE code=$c AND used_count > 0";
            cmd.Parameters.AddWithValue("$c", norm);
            cmd.ExecuteNonQuery();
        }
    }

    // =========================================================================
    // CDK & Word Redeem Campaigns (Dual Anti-Dup Isolation)
    // =========================================================================
    public List<CdkCampaignRow> ListCampaigns()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT c.id,c.name,c.mode,c.word_code,c.max_per_account,c.max_total,c.expires_at,
                   c.gold,c.cera,c.token_cera,c.items_json,c.enabled,c.created_at,
                   (SELECT COUNT(*) FROM cdk_redemptions r WHERE r.campaign_id=c.id),
                   c.privilege_days
            FROM cdk_campaigns c ORDER BY c.id DESC
            """;
        using var r = cmd.ExecuteReader();
        var list = new List<CdkCampaignRow>();
        while (r.Read())
        {
            list.Add(new(r.GetInt64(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3),
                r.GetInt32(4), r.GetInt32(5), r.IsDBNull(6) ? null : r.GetInt64(6),
                checked((uint)r.GetInt64(7)), r.GetInt32(8), r.GetInt32(9), r.GetString(10),
                r.GetInt32(11) != 0, r.GetInt64(12), r.GetInt32(13), r.GetInt32(14)));
        }
        return list;
    }

    public (long CampaignId, List<string> GeneratedCodes) CreateCampaign(
        string name, string mode, string? wordCode, int generateCount, int maxPerAccount, int maxTotal,
        long? expiresAt, uint gold, int cera, int tokenCera, string itemsJson, int privilegeDays = 0)
    {
        if (mode is not ("single_cdk" or "word_code")) throw new ArgumentException("mode 必须是 single_cdk 或 word_code");
        string? normWord = mode == "word_code" ? (wordCode ?? "").Trim().ToUpperInvariant() : null;
        if (mode == "word_code" && string.IsNullOrWhiteSpace(normWord)) throw new ArgumentException("口令码不能为空");

        var generated = new List<string>();
        lock (writeLock)
        {
            using var conn = Open();
            using var tx = conn.BeginTransaction();
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            using var ins = conn.CreateCommand();
            ins.Transaction = tx;
            ins.CommandText = """
                INSERT INTO cdk_campaigns(name,mode,word_code,max_per_account,max_total,expires_at,gold,cera,token_cera,items_json,privilege_days,enabled,created_at)
                VALUES($n,$m,$w,$mpa,$mt,$exp,$g,$c,$tc,$ij,$pd,1,$now);
                SELECT last_insert_rowid();
                """;
            ins.Parameters.AddWithValue("$n", name.Trim());
            ins.Parameters.AddWithValue("$m", mode);
            ins.Parameters.AddWithValue("$w", (object?)normWord ?? DBNull.Value);
            ins.Parameters.AddWithValue("$mpa", Math.Max(1, maxPerAccount));
            ins.Parameters.AddWithValue("$mt", Math.Max(0, maxTotal));
            ins.Parameters.AddWithValue("$exp", (object?)expiresAt ?? DBNull.Value);
            ins.Parameters.AddWithValue("$g", (long)gold);
            ins.Parameters.AddWithValue("$c", Math.Max(0, cera));
            ins.Parameters.AddWithValue("$tc", Math.Max(0, tokenCera));
            ins.Parameters.AddWithValue("$ij", string.IsNullOrWhiteSpace(itemsJson) ? "[]" : itemsJson);
            ins.Parameters.AddWithValue("$pd", Math.Max(0, privilegeDays));
            ins.Parameters.AddWithValue("$now", now);
            long campId = (long)ins.ExecuteScalar()!;

            if (mode == "single_cdk")
            {
                int batch = Math.Clamp(generateCount, 1, 1000);
                for (int i = 0; i < batch; i++)
                {
                    string code = $"DNF95-{Convert.ToHexString(RandomNumberGenerator.GetBytes(2))}-{Convert.ToHexString(RandomNumberGenerator.GetBytes(3))}";
                    using var c = conn.CreateCommand();
                    c.Transaction = tx;
                    c.CommandText = "INSERT INTO cdk_codes(code,campaign_id) VALUES($code,$cid)";
                    c.Parameters.AddWithValue("$code", code);
                    c.Parameters.AddWithValue("$cid", campId);
                    c.ExecuteNonQuery();
                    generated.Add(code);
                }
            }
            else if (normWord is not null)
            {
                generated.Add(normWord);
            }
            tx.Commit();
            return (campId, generated);
        }
    }

    public List<CdkCodeRow> ListCampaignCodes(long campaignId)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT code,campaign_id,used_by_account,used_character,used_at FROM cdk_codes WHERE campaign_id=$cid ORDER BY used_at IS NOT NULL, code LIMIT 1000";
        cmd.Parameters.AddWithValue("$cid", campaignId);
        using var r = cmd.ExecuteReader();
        var list = new List<CdkCodeRow>();
        while (r.Read())
            list.Add(new(r.GetString(0), r.GetInt64(1), r.IsDBNull(2) ? null : r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3), r.IsDBNull(4) ? null : r.GetInt64(4)));
        return list;
    }

    public void ToggleCampaign(long campaignId, bool enabled)
    {
        lock (writeLock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE cdk_campaigns SET enabled=$e WHERE id=$id";
            cmd.Parameters.AddWithValue("$e", enabled ? 1 : 0);
            cmd.Parameters.AddWithValue("$id", campaignId);
            cmd.ExecuteNonQuery();
        }
    }

    public List<CdkRedemptionRow> ListRedemptions(int limit = 200)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT r.id,r.campaign_id,c.name,r.code,r.account,r.character_name,r.delivery_status,r.delivery_detail,r.created_at
            FROM cdk_redemptions r LEFT JOIN cdk_campaigns c ON c.id=r.campaign_id
            ORDER BY r.id DESC LIMIT $lim
            """;
        cmd.Parameters.AddWithValue("$lim", Math.Clamp(limit, 1, 1000));
        using var r = cmd.ExecuteReader();
        var list = new List<CdkRedemptionRow>();
        while (r.Read())
            list.Add(new(r.GetInt64(0), r.GetInt64(1), r.IsDBNull(2) ? "" : r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetString(6), r.GetString(7), r.GetInt64(8)));
        return list;
    }

    // 原子校验并锁定一次 CDK / 口令码兑换，确保单次防并发双领
    public bool TryReserveRedemption(string rawCode, string account, string characterName,
        out CdkCampaignRow? campaign, out long redemptionId, out string error)
    {
        campaign = null;
        redemptionId = 0;
        error = "";
        string code = rawCode.Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(code)) { error = "兑换码不能为空"; return false; }

        lock (writeLock)
        {
            using var conn = Open();
            using var tx = conn.BeginTransaction();
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

            // 1. Check word_code first
            long? campId = null;
            bool isSingleCdk = false;
            using (var w = conn.CreateCommand())
            {
                w.Transaction = tx;
                w.CommandText = "SELECT id FROM cdk_campaigns WHERE mode='word_code' AND word_code=$c";
                w.Parameters.AddWithValue("$c", code);
                if (w.ExecuteScalar() is long wid) campId = wid;
            }
            if (campId is null)
            {
                using var s = conn.CreateCommand();
                s.Transaction = tx;
                s.CommandText = "SELECT campaign_id, used_by_account FROM cdk_codes WHERE code=$c";
                s.Parameters.AddWithValue("$c", code);
                using var sr = s.ExecuteReader();
                if (!sr.Read()) { error = "兑换码或口令码无效"; return false; }
                if (!sr.IsDBNull(1)) { error = "该 CDK 已被兑换过"; return false; }
                campId = sr.GetInt64(0);
                isSingleCdk = true;
            }

            // 2. Load campaign & check rules
            using (var c = conn.CreateCommand())
            {
                c.Transaction = tx;
                c.CommandText = "SELECT id,name,mode,word_code,max_per_account,max_total,expires_at,gold,cera,token_cera,items_json,enabled,created_at,privilege_days FROM cdk_campaigns WHERE id=$id";
                c.Parameters.AddWithValue("$id", campId.Value);
                using var cr = c.ExecuteReader();
                if (!cr.Read()) { error = "兑换活动不存在"; return false; }
                campaign = new(cr.GetInt64(0), cr.GetString(1), cr.GetString(2), cr.IsDBNull(3) ? null : cr.GetString(3),
                    cr.GetInt32(4), cr.GetInt32(5), cr.IsDBNull(6) ? null : cr.GetInt64(6),
                    checked((uint)cr.GetInt64(7)), cr.GetInt32(8), cr.GetInt32(9), cr.GetString(10),
                    cr.GetInt32(11) != 0, cr.GetInt64(12), 0, cr.GetInt32(13));
            }

            if (!campaign.Enabled) { error = "该活动已停用"; return false; }
            if (campaign.ExpiresAt is { } exp && exp < now) { error = "该兑换码已过期"; return false; }

            // Check per-account limit
            using (var cnt = conn.CreateCommand())
            {
                cnt.Transaction = tx;
                cnt.CommandText = "SELECT COUNT(*) FROM cdk_redemptions WHERE campaign_id=$cid AND account=$a";
                cnt.Parameters.AddWithValue("$cid", campaign.Id);
                cnt.Parameters.AddWithValue("$a", account);
                if ((long)cnt.ExecuteScalar()! >= campaign.MaxPerAccount)
                { error = $"本账号已达该活动领取上限（{campaign.MaxPerAccount} 次）"; return false; }
            }

            // Check total limit
            if (campaign.MaxTotal > 0)
            {
                using var tot = conn.CreateCommand();
                tot.Transaction = tx;
                tot.CommandText = "SELECT COUNT(*) FROM cdk_redemptions WHERE campaign_id=$cid";
                tot.Parameters.AddWithValue("$cid", campaign.Id);
                if ((long)tot.ExecuteScalar()! >= campaign.MaxTotal)
                { error = "该口令码全服名额已领完"; return false; }
            }

            if (isSingleCdk)
            {
                using var upd = conn.CreateCommand();
                upd.Transaction = tx;
                upd.CommandText = "UPDATE cdk_codes SET used_by_account=$a, used_character=$ch, used_at=$now WHERE code=$c AND used_by_account IS NULL";
                upd.Parameters.AddWithValue("$a", account);
                upd.Parameters.AddWithValue("$ch", characterName);
                upd.Parameters.AddWithValue("$now", now);
                upd.Parameters.AddWithValue("$c", code);
                if (upd.ExecuteNonQuery() != 1) { error = "CDK 已被他人抢先兑换"; return false; }
            }

            using var ins = conn.CreateCommand();
            ins.Transaction = tx;
            ins.CommandText = """
                INSERT INTO cdk_redemptions(campaign_id,code,account,character_name,delivery_status,delivery_detail,created_at)
                VALUES($cid,$code,$a,$ch,'pending','',$now);
                SELECT last_insert_rowid();
                """;
            ins.Parameters.AddWithValue("$cid", campaign.Id);
            ins.Parameters.AddWithValue("$code", code);
            ins.Parameters.AddWithValue("$a", account);
            ins.Parameters.AddWithValue("$ch", characterName);
            ins.Parameters.AddWithValue("$now", now);
            redemptionId = (long)ins.ExecuteScalar()!;
            tx.Commit();
            return true;
        }
    }

    public void UpdateRedemptionStatus(long redemptionId, string status, string detail)
    {
        lock (writeLock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE cdk_redemptions SET delivery_status=$s, delivery_detail=$d WHERE id=$id";
            cmd.Parameters.AddWithValue("$s", status);
            cmd.Parameters.AddWithValue("$d", detail);
            cmd.Parameters.AddWithValue("$id", redemptionId);
            cmd.ExecuteNonQuery();
        }
    }

    // =========================================================================
    // Bans (Account / IP / Machine)
    // =========================================================================
    public List<BanRow> ListBans(bool activeOnly = false)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        cmd.CommandText = activeOnly
            ? "SELECT id,target_type,target_value,reason,expires_at,created_by,created_at,revoked_at FROM player_bans WHERE revoked_at IS NULL AND (expires_at IS NULL OR expires_at > $now) ORDER BY id DESC"
            : "SELECT id,target_type,target_value,reason,expires_at,created_by,created_at,revoked_at FROM player_bans ORDER BY id DESC LIMIT 300";
        cmd.Parameters.AddWithValue("$now", now);
        using var r = cmd.ExecuteReader();
        var list = new List<BanRow>();
        while (r.Read())
            list.Add(new(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.IsDBNull(4) ? null : r.GetInt64(4), r.GetString(5), r.GetInt64(6), r.IsDBNull(7) ? null : r.GetInt64(7)));
        return list;
    }

    public string? FindActiveBanReason(string targetType, string targetValue)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT reason FROM player_bans WHERE target_type=$t AND target_value=$v AND revoked_at IS NULL AND (expires_at IS NULL OR expires_at > $now) ORDER BY id DESC LIMIT 1";
        cmd.Parameters.AddWithValue("$t", targetType);
        cmd.Parameters.AddWithValue("$v", targetValue);
        cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        return cmd.ExecuteScalar() as string;
    }

    public long AddBan(string targetType, string targetValue, string reason, long? expiresAt, string createdBy)
    {
        lock (writeLock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "INSERT INTO player_bans(target_type,target_value,reason,expires_at,created_by,created_at) VALUES($t,$v,$r,$e,$cb,$now); SELECT last_insert_rowid();";
            cmd.Parameters.AddWithValue("$t", targetType);
            cmd.Parameters.AddWithValue("$v", targetValue.Trim());
            cmd.Parameters.AddWithValue("$r", reason ?? "");
            cmd.Parameters.AddWithValue("$e", (object?)expiresAt ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$cb", createdBy);
            cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            return (long)cmd.ExecuteScalar()!;
        }
    }

    public void RevokeBan(long id)
    {
        lock (writeLock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE player_bans SET revoked_at=$now WHERE id=$id";
            cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
    }

    // =========================================================================
    // Account-Shared Privilege Card
    // =========================================================================
    public List<PrivilegeAccountRow> ListPrivilegeAccounts()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT account,granted_at,expires_at,note FROM privilege_card_accounts ORDER BY granted_at DESC";
        using var r = cmd.ExecuteReader();
        var list = new List<PrivilegeAccountRow>();
        while (r.Read())
            list.Add(new(r.GetString(0), r.GetInt64(1), r.IsDBNull(2) ? null : r.GetInt64(2), r.GetString(3)));
        return list;
    }

    public void GrantPrivilegeCard(string account, int? days, string note, bool additive = false)
    {
        lock (writeLock)
        {
            using var conn = Open();
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            long? exp = days is > 0 ? now + days.Value * 86400L : null;
            if (additive && days is > 0)
            {
                using var sel = conn.CreateCommand();
                sel.CommandText = "SELECT expires_at FROM privilege_card_accounts WHERE account=$a";
                sel.Parameters.AddWithValue("$a", account.Trim());
                using var r = sel.ExecuteReader();
                if (r.Read())
                {
                    if (r.IsDBNull(0)) exp = null; // 已是永久特权保持永久
                    else
                    {
                        long existingExp = r.GetInt64(0);
                        long baseTime = existingExp > now ? existingExp : now;
                        exp = baseTime + days.Value * 86400L;
                    }
                }
            }
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO privilege_card_accounts(account,granted_at,expires_at,note) VALUES($a,$now,$exp,$note)
                ON CONFLICT(account) DO UPDATE SET granted_at=excluded.granted_at, expires_at=excluded.expires_at, note=excluded.note
                """;
            cmd.Parameters.AddWithValue("$a", account.Trim());
            cmd.Parameters.AddWithValue("$now", now);
            cmd.Parameters.AddWithValue("$exp", (object?)exp ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$note", note ?? "");
            cmd.ExecuteNonQuery();
        }
    }

    public string[] GetActivePrivilegeAccountList()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT account FROM privilege_card_accounts WHERE expires_at IS NULL OR expires_at > $now";
        cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        using var r = cmd.ExecuteReader();
        var list = new List<string>();
        while (r.Read()) list.Add(r.GetString(0));
        return [.. list];
    }

    public void RevokePrivilegeCard(string account)
    {
        lock (writeLock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM privilege_card_accounts WHERE account=$a";
            cmd.Parameters.AddWithValue("$a", account.Trim());
            cmd.ExecuteNonQuery();
        }
    }

    public bool HasActivePrivilegeCard(string account)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT expires_at FROM privilege_card_accounts WHERE account=$a";
        cmd.Parameters.AddWithValue("$a", account);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return false;
        return r.IsDBNull(0) || r.GetInt64(0) > DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    }

    public static int CurrentServiceDayUtc8()
    {
        var bj = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).AddHours(-6);
        return int.Parse(bj.ToString("yyyyMMdd"));
    }

    public bool HasClaimedPrivilegeToday(string account)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM privilege_daily_claims WHERE account=$a AND service_day=$d";
        cmd.Parameters.AddWithValue("$a", account);
        cmd.Parameters.AddWithValue("$d", CurrentServiceDayUtc8());
        return cmd.ExecuteScalar() is not null;
    }

    public bool TryReservePrivilegeDailyClaim(string account, string characterName, uint gold, int cera, string itemsJson)
    {
        lock (writeLock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT OR IGNORE INTO privilege_daily_claims(account,service_day,character_name,gold,cera,items_json,claimed_at)
                VALUES($a,$d,$ch,$g,$c,$ij,$now)
                """;
            cmd.Parameters.AddWithValue("$a", account);
            cmd.Parameters.AddWithValue("$d", CurrentServiceDayUtc8());
            cmd.Parameters.AddWithValue("$ch", characterName);
            cmd.Parameters.AddWithValue("$g", (long)gold);
            cmd.Parameters.AddWithValue("$c", cera);
            cmd.Parameters.AddWithValue("$ij", itemsJson);
            cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            return cmd.ExecuteNonQuery() == 1;
        }
    }

    // =========================================================================
    // Abyss Ranking Totals & Cursor
    // =========================================================================
    public long GetAbyssCursor()
    {
        using var conn = Open();
        string? raw = GetKvRaw(conn, "abyss_last_seq");
        return long.TryParse(raw, out long seq) ? seq : 0;
    }

    public void RecordAbyssBatch(long maxSequence, IEnumerable<(string Week, int CharId, string CharName, string Account, int Cera, string ItemName)> items)
    {
        lock (writeLock)
        {
            using var conn = Open();
            using var tx = conn.BeginTransaction();
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var seenRun = new HashSet<(string Week, int CharId)>();
            foreach (var it in items)
            {
                int runInc = seenRun.Add((it.Week, it.CharId)) ? 1 : 0;
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT INTO abyss_ranking_totals(week_key,character_id,character_name,account,epics,runs,cera_rewarded,last_item_name,updated_at)
                    VALUES($w,$cid,$cn,$a,1,$run,$cera,$item,$now)
                    ON CONFLICT(week_key,character_id) DO UPDATE SET
                        character_name=excluded.character_name,
                        epics=epics+1,
                        runs=runs+$run,
                        cera_rewarded=cera_rewarded+excluded.cera_rewarded,
                        last_item_name=excluded.last_item_name,
                        updated_at=excluded.updated_at
                    """;
                cmd.Parameters.AddWithValue("$w", it.Week);
                cmd.Parameters.AddWithValue("$cid", it.CharId);
                cmd.Parameters.AddWithValue("$cn", it.CharName);
                cmd.Parameters.AddWithValue("$a", it.Account);
                cmd.Parameters.AddWithValue("$run", runInc);
                cmd.Parameters.AddWithValue("$cera", it.Cera);
                cmd.Parameters.AddWithValue("$item", it.ItemName);
                cmd.Parameters.AddWithValue("$now", now);
                cmd.ExecuteNonQuery();
            }
            SetKvRaw(conn, "abyss_last_seq", maxSequence.ToString());
            tx.Commit();
        }
    }

    public List<AbyssRankingRow> QueryAbyssRanking(string? weekKey, int limit = 50)
    {
        using var conn = Open();
        string wk = string.IsNullOrWhiteSpace(weekKey) ? CurrentIsoWeekUtc8() : weekKey.Trim();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT week_key,character_id,character_name,account,epics,cera_rewarded,last_item_name,updated_at,
                   CASE WHEN runs > 0 THEN runs ELSE epics END AS effective_runs
            FROM abyss_ranking_totals WHERE week_key=$w
            ORDER BY epics DESC, updated_at ASC LIMIT $lim
            """;
        cmd.Parameters.AddWithValue("$w", wk);
        cmd.Parameters.AddWithValue("$lim", Math.Clamp(limit, 1, 200));
        using var r = cmd.ExecuteReader();
        var list = new List<AbyssRankingRow>();
        int rank = 0;
        while (r.Read())
        {
            int epics = r.GetInt32(4);
            int runs = Math.Max(1, r.GetInt32(8));
            double avg = Math.Round((double)epics / runs, 2);
            list.Add(new(++rank, r.GetString(0), r.GetInt32(1), r.GetString(2), r.GetString(3), epics, r.GetInt32(5), r.GetString(6), r.GetInt64(7), runs, avg));
        }
        return list;
    }

    public static (string Start, string End) GetWeekRangeUtc8(string weekKey)
    {
        try
        {
            var parts = weekKey.Split("-W", StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2 && int.TryParse(parts[0], out int y) && int.TryParse(parts[1], out int w))
            {
                DateTime mon = System.Globalization.ISOWeek.ToDateTime(y, w, DayOfWeek.Monday);
                DateTime nextMon = mon.AddDays(7);
                return (mon.ToString("yyyy.MM.dd 00:00"), nextMon.ToString("yyyy.MM.dd 00:00"));
            }
        }
        catch { }
        var bj = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).Date;
        int diff = ((int)bj.DayOfWeek + 6) % 7;
        DateTime curMon = bj.AddDays(-diff);
        return (curMon.ToString("yyyy.MM.dd 00:00"), curMon.AddDays(7).ToString("yyyy.MM.dd 00:00"));
    }

    public List<string> ListAbyssWeeks()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT DISTINCT week_key FROM abyss_ranking_totals ORDER BY week_key DESC LIMIT 20";
        using var r = cmd.ExecuteReader();
        var list = new List<string>();
        while (r.Read()) list.Add(r.GetString(0));
        string cur = CurrentIsoWeekUtc8();
        if (!list.Contains(cur)) list.Insert(0, cur);
        return list;
    }

    public static string CurrentIsoWeekUtc8()
    {
        var bj = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8));
        return $"{System.Globalization.ISOWeek.GetYear(bj.DateTime)}-W{System.Globalization.ISOWeek.GetWeekOfYear(bj.DateTime):00}";
    }

    // =========================================================================
    // Audit Log
    // =========================================================================
    public void AppendAudit(string op, string action, string target, string detail, bool ok)
    {
        lock (writeLock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "INSERT INTO ops_audit_log(utc,operator,action,target,detail,ok) VALUES($u,$o,$a,$t,$d,$ok)";
            cmd.Parameters.AddWithValue("$u", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            cmd.Parameters.AddWithValue("$o", op);
            cmd.Parameters.AddWithValue("$a", action);
            cmd.Parameters.AddWithValue("$t", target);
            cmd.Parameters.AddWithValue("$d", detail.Length > 500 ? detail[..500] : detail);
            cmd.Parameters.AddWithValue("$ok", ok ? 1 : 0);
            cmd.ExecuteNonQuery();
        }
    }

    public List<AuditLogRow> ListAudit(int limit = 200)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id,utc,operator,action,target,detail,ok FROM ops_audit_log ORDER BY id DESC LIMIT $lim";
        cmd.Parameters.AddWithValue("$lim", Math.Clamp(limit, 1, 1000));
        using var r = cmd.ExecuteReader();
        var list = new List<AuditLogRow>();
        while (r.Read())
            list.Add(new(r.GetInt64(0), r.GetInt64(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetInt32(6) != 0));
        return list;
    }

    // =========================================================================
    // Account Login IP Tracking, Mail Templates & History, Activity Schedules
    // =========================================================================
    public void RecordAccountLogin(string account, string ip)
    {
        lock (writeLock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO account_login_log(account,last_ip,last_login_at) VALUES($a,$ip,$now)
                ON CONFLICT(account) DO UPDATE SET last_ip=excluded.last_ip, last_login_at=excluded.last_login_at
                """;
            cmd.Parameters.AddWithValue("$a", account.Trim().ToLowerInvariant());
            cmd.Parameters.AddWithValue("$ip", ip ?? "");
            cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            cmd.ExecuteNonQuery();
        }
    }

    public Dictionary<string, AccountLoginInfo> GetAccountLoginMap()
    {
        using var conn = Open();
        var map = new Dictionary<string, AccountLoginInfo>(StringComparer.OrdinalIgnoreCase);
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT account, ip, created_at FROM register_ip_log";
            using var r = cmd.ExecuteReader();
            while (r.Read())
                map[r.GetString(0)] = new(r.GetString(0), r.GetString(1), r.GetInt64(2));
        }
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT account, last_ip, last_login_at FROM account_login_log";
            using var r = cmd.ExecuteReader();
            while (r.Read())
                map[r.GetString(0)] = new(r.GetString(0), r.GetString(1), r.GetInt64(2));
        }
        return map;
    }

    public int CountTodayRegistrations()
    {
        var bjToday = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).Date;
        long startSec = new DateTimeOffset(bjToday, TimeSpan.FromHours(8)).ToUnixTimeSeconds();
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM register_ip_log WHERE created_at >= $s";
        cmd.Parameters.AddWithValue("$s", startSec);
        return checked((int)(long)cmd.ExecuteScalar()!);
    }

    public List<MailTemplateRow> ListMailTemplates()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id,name,title,body,gold,items_json,created_at FROM mail_templates ORDER BY id DESC LIMIT 100";
        using var r = cmd.ExecuteReader();
        var list = new List<MailTemplateRow>();
        while (r.Read())
            list.Add(new(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), checked((uint)r.GetInt64(4)), r.GetString(5), r.GetInt64(6)));
        return list;
    }

    public long SaveMailTemplate(string name, string title, string body, uint gold, string itemsJson)
    {
        lock (writeLock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "INSERT INTO mail_templates(name,title,body,gold,items_json,created_at) VALUES($n,$t,$b,$g,$ij,$now); SELECT last_insert_rowid();";
            cmd.Parameters.AddWithValue("$n", name.Trim());
            cmd.Parameters.AddWithValue("$t", title ?? "");
            cmd.Parameters.AddWithValue("$b", body ?? "");
            cmd.Parameters.AddWithValue("$g", (long)gold);
            cmd.Parameters.AddWithValue("$ij", string.IsNullOrWhiteSpace(itemsJson) ? "[]" : itemsJson);
            cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            return (long)cmd.ExecuteScalar()!;
        }
    }

    public void DeleteMailTemplate(long id)
    {
        lock (writeLock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM mail_templates WHERE id=$id";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
    }

    public void RecordMailHistory(string op, string targetDesc, string title, string body, uint gold, string itemsJson, string status)
    {
        lock (writeLock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "INSERT INTO mail_send_history(operator,target_desc,title,body,gold,items_json,status,created_at) VALUES($o,$td,$t,$b,$g,$ij,$s,$now)";
            cmd.Parameters.AddWithValue("$o", op);
            cmd.Parameters.AddWithValue("$td", targetDesc);
            cmd.Parameters.AddWithValue("$t", title ?? "");
            cmd.Parameters.AddWithValue("$b", body ?? "");
            cmd.Parameters.AddWithValue("$g", (long)gold);
            cmd.Parameters.AddWithValue("$ij", string.IsNullOrWhiteSpace(itemsJson) ? "[]" : itemsJson);
            cmd.Parameters.AddWithValue("$s", status);
            cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            cmd.ExecuteNonQuery();
        }
    }

    public List<MailHistoryRow> ListMailHistory(int limit = 150)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id,operator,target_desc,title,body,gold,items_json,status,created_at FROM mail_send_history ORDER BY id DESC LIMIT $lim";
        cmd.Parameters.AddWithValue("$lim", Math.Clamp(limit, 1, 500));
        using var r = cmd.ExecuteReader();
        var list = new List<MailHistoryRow>();
        while (r.Read())
            list.Add(new(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), checked((uint)r.GetInt64(5)), r.GetString(6), r.GetString(7), r.GetInt64(8)));
        return list;
    }

    public List<ActivityScheduleRow> ListActivitySchedules()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id,name,activity_type,mode,start_at,end_at,weekdays_json,daily_time,eligibility,
                   mail_title,mail_body,gold,items_json,params_json,enabled,state,last_run_at,created_at
            FROM activity_schedules ORDER BY id DESC
            """;
        using var r = cmd.ExecuteReader();
        var list = new List<ActivityScheduleRow>();
        while (r.Read())
        {
            list.Add(new(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetInt64(4), r.GetInt64(5),
                r.GetString(6), r.GetString(7), r.GetString(8), r.GetString(9), r.GetString(10),
                checked((uint)r.GetInt64(11)), r.GetString(12), r.GetString(13), r.GetInt32(14) != 0,
                r.GetString(15), r.IsDBNull(16) ? null : r.GetInt64(16), r.GetInt64(17)));
        }
        return list;
    }

    public long UpsertActivitySchedule(long? id, string name, string activityType, string mode, long startAt, long endAt,
        string weekdaysJson, string dailyTime, string eligibility, string mailTitle, string mailBody,
        uint gold, string itemsJson, string paramsJson, bool enabled)
    {
        lock (writeLock)
        {
            using var conn = Open();
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            using var cmd = conn.CreateCommand();
            if (id is > 0)
            {
                cmd.CommandText = """
                    UPDATE activity_schedules SET name=$n, activity_type=$at, mode=$m, start_at=$sa, end_at=$ea,
                        weekdays_json=$wj, daily_time=$dt, eligibility=$el, mail_title=$mt, mail_body=$mb,
                        gold=$g, items_json=$ij, params_json=$pj, enabled=$en, state=$st
                    WHERE id=$id
                    """;
                cmd.Parameters.AddWithValue("$id", id.Value);
            }
            else
            {
                cmd.CommandText = """
                    INSERT INTO activity_schedules(name,activity_type,mode,start_at,end_at,weekdays_json,daily_time,eligibility,mail_title,mail_body,gold,items_json,params_json,enabled,state,created_at)
                    VALUES($n,$at,$m,$sa,$ea,$wj,$dt,$el,$mt,$mb,$g,$ij,$pj,$en,$st,$now);
                    SELECT last_insert_rowid();
                    """;
                cmd.Parameters.AddWithValue("$now", now);
            }
            cmd.Parameters.AddWithValue("$n", name.Trim());
            cmd.Parameters.AddWithValue("$at", activityType);
            cmd.Parameters.AddWithValue("$m", mode);
            cmd.Parameters.AddWithValue("$sa", startAt);
            cmd.Parameters.AddWithValue("$ea", endAt);
            cmd.Parameters.AddWithValue("$wj", string.IsNullOrWhiteSpace(weekdaysJson) ? "[]" : weekdaysJson);
            cmd.Parameters.AddWithValue("$dt", dailyTime ?? "20:00");
            cmd.Parameters.AddWithValue("$el", eligibility ?? "per_char_daily_online");
            cmd.Parameters.AddWithValue("$mt", mailTitle ?? "每日在线奖励");
            cmd.Parameters.AddWithValue("$mb", mailBody ?? "");
            cmd.Parameters.AddWithValue("$g", (long)gold);
            cmd.Parameters.AddWithValue("$ij", string.IsNullOrWhiteSpace(itemsJson) ? "[]" : itemsJson);
            cmd.Parameters.AddWithValue("$pj", string.IsNullOrWhiteSpace(paramsJson) ? "{}" : paramsJson);
            cmd.Parameters.AddWithValue("$en", enabled ? 1 : 0);
            cmd.Parameters.AddWithValue("$st", enabled ? "pending" : "disabled");
            if (id is > 0) { cmd.ExecuteNonQuery(); return id.Value; }
            return (long)cmd.ExecuteScalar()!;
        }
    }

    public void ToggleActivitySchedule(long id, bool enabled)
    {
        lock (writeLock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE activity_schedules SET enabled=$e, state=$s WHERE id=$id";
            cmd.Parameters.AddWithValue("$e", enabled ? 1 : 0);
            cmd.Parameters.AddWithValue("$s", enabled ? "pending" : "disabled");
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
    }

    public void DeleteActivitySchedule(long id)
    {
        lock (writeLock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM activity_schedules WHERE id=$id";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
    }

    public void MarkActivityState(long id, string state, long? lastRunAt)
    {
        lock (writeLock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE activity_schedules SET state=$s, last_run_at=$lr WHERE id=$id";
            cmd.Parameters.AddWithValue("$s", state);
            cmd.Parameters.AddWithValue("$lr", (object?)lastRunAt ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
    }

    public void RecordActivityRun(long scheduleId, string scheduleName, string activityType, string summary, bool ok)
    {
        lock (writeLock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "INSERT INTO activity_runs(schedule_id,schedule_name,activity_type,summary,ok,created_at) VALUES($sid,$sn,$at,$sum,$ok,$now)";
            cmd.Parameters.AddWithValue("$sid", scheduleId);
            cmd.Parameters.AddWithValue("$sn", scheduleName);
            cmd.Parameters.AddWithValue("$at", activityType);
            cmd.Parameters.AddWithValue("$sum", summary);
            cmd.Parameters.AddWithValue("$ok", ok ? 1 : 0);
            cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            cmd.ExecuteNonQuery();
        }
    }

    public List<ActivityRunRow> ListActivityRuns(int limit = 150)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id,schedule_id,schedule_name,activity_type,summary,ok,created_at FROM activity_runs ORDER BY id DESC LIMIT $lim";
        cmd.Parameters.AddWithValue("$lim", Math.Clamp(limit, 1, 500));
        using var r = cmd.ExecuteReader();
        var list = new List<ActivityRunRow>();
        while (r.Read())
            list.Add(new(r.GetInt64(0), r.GetInt64(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetInt32(5) != 0, r.GetInt64(6)));
        return list;
    }

    // =========================================================================
    // Server Console Helpers (KV, Pairing, Update Tasks, Backup Policy, Attention)
    // =========================================================================
    public string? GetKv(string key)
    {
        using var conn = Open();
        return GetKvRaw(conn, key);
    }

    public void SetKv(string key, string value)
    {
        lock (writeLock)
        {
            using var conn = Open();
            SetKvRaw(conn, key, value);
        }
    }

    public (string? Username, long ExpiresAt) GetAdminSessionInfo(string? token)
    {
        if (string.IsNullOrWhiteSpace(token)) return (null, 0);
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT username, expires_at FROM admin_sessions WHERE token=$t";
        cmd.Parameters.AddWithValue("$t", token);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return (null, 0);
        long exp = r.GetInt64(1);
        if (exp < DateTimeOffset.UtcNow.ToUnixTimeSeconds()) return (null, 0);
        return (r.GetString(0), exp);
    }

    private static string GeneratePairingCodeString()
    {
        const string alphabet = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ";
        byte[] bytes = RandomNumberGenerator.GetBytes(16);
        var chars = new char[16];
        for (int i = 0; i < 16; i++) chars[i] = alphabet[bytes[i] % alphabet.Length];
        return new string(chars);
    }

    public (string Code, bool Enabled) GetPairingState()
    {
        lock (writeLock)
        {
            using var conn = Open();
            string? code = GetKvRaw(conn, "gm_pairing_code");
            if (string.IsNullOrWhiteSpace(code))
            {
                code = GeneratePairingCodeString();
                SetKvRaw(conn, "gm_pairing_code", code);
            }
            bool enabled = GetKvRaw(conn, "gm_pairing_enabled") != "0";
            return (code, enabled);
        }
    }

    public string RotatePairingCode()
    {
        lock (writeLock)
        {
            using var conn = Open();
            string code = GeneratePairingCodeString();
            SetKvRaw(conn, "gm_pairing_code", code);
            return code;
        }
    }

    public void SetPairingEnabled(bool enabled)
    {
        lock (writeLock)
        {
            using var conn = Open();
            SetKvRaw(conn, "gm_pairing_enabled", enabled ? "1" : "0");
        }
    }

    public (bool Ok, string? Token, string? Error) AdminPairLogin(string code, string clientIp)
    {
        lock (writeLock)
        {
            using var conn = Open();
            bool enabled = GetKvRaw(conn, "gm_pairing_enabled") != "0";
            if (!enabled) return (false, null, "配对入口已关闭，请在管理中心「连接与安全」开启");
            string expected = (GetKvRaw(conn, "gm_pairing_code") ?? "").Trim();
            if (string.IsNullOrEmpty(expected) || !CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes((code ?? "").Trim().ToUpperInvariant())))
            {
                return (false, null, "配对码不正确");
            }
            string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            long exp = now + 12 * 3600;
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "INSERT INTO admin_sessions(token, username, expires_at, created_at) VALUES($t, 'admin', $e, $now)";
            cmd.Parameters.AddWithValue("$t", token);
            cmd.Parameters.AddWithValue("$e", exp);
            cmd.Parameters.AddWithValue("$now", now);
            cmd.ExecuteNonQuery();
            return (true, token, null);
        }
    }

    public void RecordUpdateTask(string targetVersion, string kind, bool ok, string detail)
    {
        lock (writeLock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "INSERT INTO ops_update_tasks(created_at,target_version,kind,ok,detail) VALUES($now,$v,$k,$ok,$d)";
            cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            cmd.Parameters.AddWithValue("$v", targetVersion);
            cmd.Parameters.AddWithValue("$k", kind);
            cmd.Parameters.AddWithValue("$ok", ok ? 1 : 0);
            cmd.Parameters.AddWithValue("$d", detail);
            cmd.ExecuteNonQuery();
        }
    }

    public List<OpsUpdateTaskRow> ListUpdateTasks(int limit = 50)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id,created_at,target_version,kind,ok,detail FROM ops_update_tasks ORDER BY id DESC LIMIT $lim";
        cmd.Parameters.AddWithValue("$lim", Math.Clamp(limit, 1, 200));
        using var r = cmd.ExecuteReader();
        var list = new List<OpsUpdateTaskRow>();
        while (r.Read())
            list.Add(new(r.GetInt64(0), r.GetInt64(1), r.GetString(2), r.GetString(3), r.GetInt32(4) != 0, r.GetString(5)));
        return list;
    }

    public BackupPolicyVersionRow RecordBackupPolicyVersion(bool enabled, int intervalHours, int keepCount, string publishedBy)
    {
        lock (writeLock)
        {
            using var conn = Open();
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO backup_policy_versions(enabled,interval_hours,keep_count,published_by,published_at)
                VALUES($en,$ih,$kc,$pb,$pa);
                SELECT last_insert_rowid();
                """;
            cmd.Parameters.AddWithValue("$en", enabled ? 1 : 0);
            cmd.Parameters.AddWithValue("$ih", intervalHours);
            cmd.Parameters.AddWithValue("$kc", keepCount);
            cmd.Parameters.AddWithValue("$pb", publishedBy);
            cmd.Parameters.AddWithValue("$pa", now);
            int ver = Convert.ToInt32((long)cmd.ExecuteScalar()!);
            return new BackupPolicyVersionRow(ver, enabled, intervalHours, keepCount, publishedBy, now);
        }
    }

    public List<BackupPolicyVersionRow> ListBackupPolicyVersions(int limit = 30)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT version,enabled,interval_hours,keep_count,published_by,published_at FROM backup_policy_versions ORDER BY version DESC LIMIT $lim";
        cmd.Parameters.AddWithValue("$lim", Math.Clamp(limit, 1, 100));
        using var r = cmd.ExecuteReader();
        var list = new List<BackupPolicyVersionRow>();
        while (r.Read())
            list.Add(new(r.GetInt32(0), r.GetInt32(1) != 0, r.GetInt32(2), r.GetInt32(3), r.GetString(4), r.GetInt64(5)));
        return list;
    }

    public BackupPolicyVersionRow? GetBackupPolicyVersion(int version)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT version,enabled,interval_hours,keep_count,published_by,published_at FROM backup_policy_versions WHERE version=$v";
        cmd.Parameters.AddWithValue("$v", version);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;
        return new(r.GetInt32(0), r.GetInt32(1) != 0, r.GetInt32(2), r.GetInt32(3), r.GetString(4), r.GetInt64(5));
    }

    public (int FailedMails, int ActiveCdks, int TotalCdks) GetAttentionStats()
    {
        using var conn = Open();
        using var c1 = conn.CreateCommand();
        c1.CommandText = "SELECT COUNT(*) FROM mail_send_history WHERE status != 'ok' AND status != 'sent'";
        int failedMails = Convert.ToInt32((long)c1.ExecuteScalar()!);

        using var c2 = conn.CreateCommand();
        c2.CommandText = "SELECT COUNT(*), COALESCE(SUM(CASE WHEN enabled!=0 THEN 1 ELSE 0 END),0) FROM cdk_campaigns";
        using var r = c2.ExecuteReader();
        int totalCdks = 0, activeCdks = 0;
        if (r.Read())
        {
            totalCdks = r.GetInt32(0);
            activeCdks = r.GetInt32(1);
        }
        return (failedMails, activeCdks, totalCdks);
    }

    // =========================================================================
    // GM Workbench Extended CRUD (CDK Edit/Delete/Revoke/Retry, Invites, Dungeon Reviews, Filtered Audit)
    // =========================================================================
    public void DeleteInvite(string code)
    {
        lock (writeLock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM invite_codes WHERE code=$c";
            cmd.Parameters.AddWithValue("$c", code.Trim().ToUpperInvariant());
            cmd.ExecuteNonQuery();
        }
    }

    public CdkCampaignRow? GetCampaignById(long id)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT c.id,c.name,c.mode,c.word_code,c.max_per_account,c.max_total,c.expires_at,
                   c.gold,c.cera,c.token_cera,c.items_json,c.enabled,c.created_at,
                   (SELECT COUNT(*) FROM cdk_redemptions r WHERE r.campaign_id=c.id),
                   c.privilege_days
            FROM cdk_campaigns c WHERE c.id=$id
            """;
        cmd.Parameters.AddWithValue("$id", id);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;
        return new(r.GetInt64(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3),
            r.GetInt32(4), r.GetInt32(5), r.IsDBNull(6) ? null : r.GetInt64(6),
            checked((uint)r.GetInt64(7)), r.GetInt32(8), r.GetInt32(9), r.GetString(10),
            r.GetInt32(11) != 0, r.GetInt64(12), r.GetInt32(13), r.GetInt32(14));
    }

    public bool UpdateCampaign(long id, string name, int maxPerAccount, int maxTotal, long? expiresAt,
        uint gold, int cera, int tokenCera, string itemsJson, int privilegeDays)
    {
        lock (writeLock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                UPDATE cdk_campaigns
                SET name=$n, max_per_account=$mpa, max_total=$mt, expires_at=$exp,
                    gold=$g, cera=$c, token_cera=$tc, items_json=$ij, privilege_days=$pd
                WHERE id=$id
                """;
            cmd.Parameters.AddWithValue("$n", name.Trim());
            cmd.Parameters.AddWithValue("$mpa", Math.Max(1, maxPerAccount));
            cmd.Parameters.AddWithValue("$mt", Math.Max(0, maxTotal));
            cmd.Parameters.AddWithValue("$exp", (object?)expiresAt ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$g", (long)gold);
            cmd.Parameters.AddWithValue("$c", Math.Max(0, cera));
            cmd.Parameters.AddWithValue("$tc", Math.Max(0, tokenCera));
            cmd.Parameters.AddWithValue("$ij", string.IsNullOrWhiteSpace(itemsJson) ? "[]" : itemsJson);
            cmd.Parameters.AddWithValue("$pd", Math.Max(0, privilegeDays));
            cmd.Parameters.AddWithValue("$id", id);
            return cmd.ExecuteNonQuery() > 0;
        }
    }

    public void DeleteCampaign(long id)
    {
        lock (writeLock)
        {
            using var conn = Open();
            using var tx = conn.BeginTransaction();
            using (var c1 = conn.CreateCommand())
            {
                c1.Transaction = tx;
                c1.CommandText = "DELETE FROM cdk_codes WHERE campaign_id=$id";
                c1.Parameters.AddWithValue("$id", id);
                c1.ExecuteNonQuery();
            }
            using (var c2 = conn.CreateCommand())
            {
                c2.Transaction = tx;
                c2.CommandText = "DELETE FROM cdk_campaigns WHERE id=$id";
                c2.Parameters.AddWithValue("$id", id);
                c2.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    public bool RevokeCampaignCode(long campaignId, string code)
    {
        lock (writeLock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE cdk_codes SET used_by_account='[REVOKED]', used_character='GM作废', used_at=$now WHERE campaign_id=$cid AND code=$code AND used_by_account IS NULL";
            cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            cmd.Parameters.AddWithValue("$cid", campaignId);
            cmd.Parameters.AddWithValue("$code", code.Trim().ToUpperInvariant());
            return cmd.ExecuteNonQuery() > 0;
        }
    }

    public CdkRedemptionRow? GetRedemptionById(long id)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT r.id,r.campaign_id,c.name,r.code,r.account,r.character_name,r.delivery_status,r.delivery_detail,r.created_at
            FROM cdk_redemptions r LEFT JOIN cdk_campaigns c ON c.id=r.campaign_id
            WHERE r.id=$id
            """;
        cmd.Parameters.AddWithValue("$id", id);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;
        return new(r.GetInt64(0), r.GetInt64(1), r.IsDBNull(2) ? "" : r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetString(6), r.GetString(7), r.GetInt64(8));
    }

    public Dictionary<string, DungeonRunReviewRow> GetAllDungeonReviews()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT run_key,status,note,reviewer,revision,updated_at FROM dungeon_run_reviews";
        using var r = cmd.ExecuteReader();
        var map = new Dictionary<string, DungeonRunReviewRow>(StringComparer.Ordinal);
        while (r.Read())
        {
            var row = new DungeonRunReviewRow(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetInt32(4), r.GetInt64(5));
            map[row.RunKey] = row;
        }
        return map;
    }

    public DungeonRunReviewRow UpsertDungeonReview(string runKey, string status, string note, string reviewer)
    {
        lock (writeLock)
        {
            using var conn = Open();
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO dungeon_run_reviews(run_key,status,note,reviewer,revision,updated_at)
                VALUES($k,$s,$n,$r,1,$now)
                ON CONFLICT(run_key) DO UPDATE SET status=excluded.status, note=excluded.note, reviewer=excluded.reviewer,
                    revision=dungeon_run_reviews.revision+1, updated_at=excluded.updated_at;
                SELECT run_key,status,note,reviewer,revision,updated_at FROM dungeon_run_reviews WHERE run_key=$k;
                """;
            cmd.Parameters.AddWithValue("$k", runKey);
            cmd.Parameters.AddWithValue("$s", status);
            cmd.Parameters.AddWithValue("$n", note ?? "");
            cmd.Parameters.AddWithValue("$r", reviewer);
            cmd.Parameters.AddWithValue("$now", now);
            using var reader = cmd.ExecuteReader();
            reader.Read();
            return new(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetInt32(4), reader.GetInt64(5));
        }
    }

    public (List<AuditLogRow> Rows, int Total) QueryAuditRecords(
        string? category, string? account, string? keyword, long? since, long? until, bool? okFilter, int page, int pageSize)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 10, 200);
        using var conn = Open();
        var where = new List<string>();
        using var cmd = conn.CreateCommand();
        using var cntCmd = conn.CreateCommand();

        void AddParam(string p, object v)
        {
            cmd.Parameters.AddWithValue(p, v);
            cntCmd.Parameters.AddWithValue(p, v);
        }

        if (!string.IsNullOrWhiteSpace(category) && category != "all")
        {
            string clause = category switch
            {
                "recharge" => "(action LIKE '%currency%' OR action LIKE '%gold%' OR action LIKE '%vault-gold%' OR action LIKE '%black-diamond%')",
                "mail_single" => "(action = 'mail-batch' OR action LIKE '%mail/item%' OR action LIKE '%mail/gold%' OR action LIKE '%mail-item%')",
                "mail_online" => "(action = 'mail-batch-online')",
                "cdk" => "(action LIKE '%cdk%' OR action LIKE '%invite%')",
                "ban" => "(action LIKE '%ban%' OR action LIKE '%kick%' OR action LIKE '%disconnect%')",
                "settings" => "(action LIKE '%config%' OR action LIKE '%setting%' OR action LIKE '%domain%' OR action LIKE '%notice%' OR action LIKE '%broadcast%')",
                _ => "1=1"
            };
            where.Add(clause);
        }
        if (!string.IsNullOrWhiteSpace(account))
        {
            where.Add("(target LIKE $acct OR detail LIKE $acct)");
            AddParam("$acct", "%" + account.Trim() + "%");
        }
        if (!string.IsNullOrWhiteSpace(keyword))
        {
            where.Add("(action LIKE $kw OR target LIKE $kw OR detail LIKE $kw OR operator LIKE $kw)");
            AddParam("$kw", "%" + keyword.Trim() + "%");
        }
        if (since is > 0) { where.Add("utc >= $since"); AddParam("$since", since.Value); }
        if (until is > 0) { where.Add("utc <= $until"); AddParam("$until", until.Value); }
        if (okFilter is { } okVal) { where.Add("ok = $ok"); AddParam("$ok", okVal ? 1 : 0); }

        string whereSql = where.Count == 0 ? "" : "WHERE " + string.Join(" AND ", where);
        cntCmd.CommandText = $"SELECT COUNT(*) FROM ops_audit_log {whereSql}";
        int total = Convert.ToInt32((long)cntCmd.ExecuteScalar()!);

        cmd.CommandText = $"SELECT id,utc,operator,action,target,detail,ok FROM ops_audit_log {whereSql} ORDER BY id DESC LIMIT $lim OFFSET $off";
        cmd.Parameters.AddWithValue("$lim", pageSize);
        cmd.Parameters.AddWithValue("$off", (page - 1) * pageSize);

        using var r = cmd.ExecuteReader();
        var list = new List<AuditLogRow>();
        while (r.Read())
            list.Add(new(r.GetInt64(0), r.GetInt64(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetInt32(6) != 0));
        return (list, total);
    }

    // =========================================================================
    // Lucky Fruit Machine (幸运水果机流水与排行榜)
    // =========================================================================
    public static string CurrentDayKeyUtc8() =>
        DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd");

    public long RecordFruitSpin(
        string account, string characterName, string betsJson, int totalBet, int totalWin, int ceraPerPoint,
        int landingIndex, string bonusType, string bonusLabel, string hitsJson, int maxMult, bool isJackpot, string jackpotText)
    {
        lock (writeLock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            cmd.CommandText = """
                INSERT INTO fruit_machine_spins(
                    utc,day_key,week_key,account,character_name,bets_json,total_bet,total_win,net_win,
                    cera_per_point,landing_index,bonus_type,bonus_label,hits_json,max_mult,is_jackpot,jackpot_text)
                VALUES($u,$dk,$wk,$a,$ch,$bj,$tb,$tw,$nw,$cpp,$li,$bt,$bl,$hj,$mm,$jp,$jt);
                SELECT last_insert_rowid();
                """;
            cmd.Parameters.AddWithValue("$u", now);
            cmd.Parameters.AddWithValue("$dk", CurrentDayKeyUtc8());
            cmd.Parameters.AddWithValue("$wk", CurrentIsoWeekUtc8());
            cmd.Parameters.AddWithValue("$a", account);
            cmd.Parameters.AddWithValue("$ch", characterName);
            cmd.Parameters.AddWithValue("$bj", betsJson);
            cmd.Parameters.AddWithValue("$tb", totalBet);
            cmd.Parameters.AddWithValue("$tw", totalWin);
            cmd.Parameters.AddWithValue("$nw", totalWin - totalBet);
            cmd.Parameters.AddWithValue("$cpp", ceraPerPoint);
            cmd.Parameters.AddWithValue("$li", landingIndex);
            cmd.Parameters.AddWithValue("$bt", bonusType ?? "");
            cmd.Parameters.AddWithValue("$bl", bonusLabel ?? "");
            cmd.Parameters.AddWithValue("$hj", hitsJson ?? "[]");
            cmd.Parameters.AddWithValue("$mm", maxMult);
            cmd.Parameters.AddWithValue("$jp", isJackpot ? 1 : 0);
            cmd.Parameters.AddWithValue("$jt", jackpotText ?? "");
            return (long)cmd.ExecuteScalar()!;
        }
    }

    public int CountFruitSpinsToday(string account)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM fruit_machine_spins WHERE account=$a AND day_key=$dk";
        cmd.Parameters.AddWithValue("$a", account);
        cmd.Parameters.AddWithValue("$dk", CurrentDayKeyUtc8());
        return Convert.ToInt32((long)cmd.ExecuteScalar()!);
    }

    public string? GetLastFruitBetsJson(string account)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT bets_json FROM fruit_machine_spins WHERE account=$a ORDER BY id DESC LIMIT 1";
        cmd.Parameters.AddWithValue("$a", account);
        return cmd.ExecuteScalar() as string;
    }

    public List<FruitLeaderRow> QueryFruitLeaderboard(string period, string mode, int limit = 20)
    {
        limit = Math.Clamp(limit, 5, 100);
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        string where = period switch
        {
            "today" => "WHERE day_key = $p",
            "week" => "WHERE week_key = $p",
            _ => ""
        };
        if (period == "today") cmd.Parameters.AddWithValue("$p", CurrentDayKeyUtc8());
        else if (period == "week") cmd.Parameters.AddWithValue("$p", CurrentIsoWeekUtc8());

        // 获分榜：按总返分/净赢降序；输分榜：按净输赢升序（输得最多排前面）
        string orderBy = mode == "loss"
            ? "ORDER BY net_win ASC, total_bet DESC"
            : "ORDER BY total_win DESC, net_win DESC";

        cmd.CommandText = $"""
            SELECT character_name, account,
                   SUM(total_bet) AS total_bet,
                   SUM(total_win) AS total_win,
                   SUM(net_win) AS net_win,
                   COUNT(*) AS spins
            FROM fruit_machine_spins
            {where}
            GROUP BY account, character_name
            {orderBy}
            LIMIT $lim
            """;
        cmd.Parameters.AddWithValue("$lim", limit);

        using var r = cmd.ExecuteReader();
        var list = new List<FruitLeaderRow>();
        int rank = 1;
        while (r.Read())
        {
            list.Add(new(rank++, r.GetString(0), r.GetString(1), r.GetInt64(2), r.GetInt64(3), r.GetInt64(4), r.GetInt32(5)));
        }
        return list;
    }

    public List<FruitJackpotRow> QueryFruitJackpots(int limit = 15)
    {
        limit = Math.Clamp(limit, 1, 50);
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id,utc,character_name,account,total_win,net_win,max_mult,bonus_label,jackpot_text
            FROM fruit_machine_spins
            WHERE is_jackpot = 1
            ORDER BY id DESC LIMIT $lim
            """;
        cmd.Parameters.AddWithValue("$lim", limit);
        using var r = cmd.ExecuteReader();
        var list = new List<FruitJackpotRow>();
        while (r.Read())
            list.Add(new(r.GetInt64(0), r.GetInt64(1), r.GetString(2), r.GetString(3), r.GetInt32(4), r.GetInt32(5), r.GetInt32(6), r.GetString(7), r.GetString(8)));
        return list;
    }

    public List<FruitSpinRow> QueryFruitHistory(string? account = null, int limit = 50)
    {
        limit = Math.Clamp(limit, 1, 200);
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        if (!string.IsNullOrWhiteSpace(account))
        {
            cmd.CommandText = """
                SELECT id,utc,day_key,week_key,account,character_name,bets_json,total_bet,total_win,net_win,
                       cera_per_point,landing_index,bonus_type,bonus_label,hits_json,max_mult,is_jackpot,jackpot_text
                FROM fruit_machine_spins WHERE account=$a ORDER BY id DESC LIMIT $lim
                """;
            cmd.Parameters.AddWithValue("$a", account.Trim().ToLowerInvariant());
        }
        else
        {
            cmd.CommandText = """
                SELECT id,utc,day_key,week_key,account,character_name,bets_json,total_bet,total_win,net_win,
                       cera_per_point,landing_index,bonus_type,bonus_label,hits_json,max_mult,is_jackpot,jackpot_text
                FROM fruit_machine_spins ORDER BY id DESC LIMIT $lim
                """;
        }
        cmd.Parameters.AddWithValue("$lim", limit);
        using var r = cmd.ExecuteReader();
        var list = new List<FruitSpinRow>();
        while (r.Read())
        {
            list.Add(new(
                r.GetInt64(0), r.GetInt64(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5),
                r.GetString(6), r.GetInt32(7), r.GetInt32(8), r.GetInt32(9), r.GetInt32(10),
                r.GetInt32(11), r.GetString(12), r.GetString(13), r.GetString(14), r.GetInt32(15),
                r.GetInt32(16) != 0, r.GetString(17)));
        }
        return list;
    }

    public FruitStatsSummary GetFruitStatsSummary()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT
                SUM(CASE WHEN day_key=$dk THEN 1 ELSE 0 END),
                COALESCE(SUM(CASE WHEN day_key=$dk THEN total_bet ELSE 0 END), 0),
                COALESCE(SUM(CASE WHEN day_key=$dk THEN total_win ELSE 0 END), 0),
                COALESCE(SUM(CASE WHEN day_key=$dk THEN (total_bet - total_win) * cera_per_point ELSE 0 END), 0),
                COUNT(*),
                COALESCE(SUM(total_bet), 0),
                COALESCE(SUM(total_win), 0),
                COALESCE(SUM((total_bet - total_win) * cera_per_point), 0)
            FROM fruit_machine_spins
            """;
        cmd.Parameters.AddWithValue("$dk", CurrentDayKeyUtc8());
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return new(0, 0, 0, 0, 0, 0, 0, 0);
        return new(
            r.IsDBNull(0) ? 0 : r.GetInt32(0),
            r.IsDBNull(1) ? 0 : r.GetInt64(1),
            r.IsDBNull(2) ? 0 : r.GetInt64(2),
            r.IsDBNull(3) ? 0 : r.GetInt64(3),
            r.IsDBNull(4) ? 0 : r.GetInt32(4),
            r.IsDBNull(5) ? 0 : r.GetInt64(5),
            r.IsDBNull(6) ? 0 : r.GetInt64(6),
            r.IsDBNull(7) ? 0 : r.GetInt64(7));
    }

    public int ResetFruitHistory(string scope)
    {
        lock (writeLock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            if (scope == "today")
            {
                cmd.CommandText = "DELETE FROM fruit_machine_spins WHERE day_key=$dk";
                cmd.Parameters.AddWithValue("$dk", CurrentDayKeyUtc8());
            }
            else if (scope == "week")
            {
                cmd.CommandText = "DELETE FROM fruit_machine_spins WHERE week_key=$wk";
                cmd.Parameters.AddWithValue("$wk", CurrentIsoWeekUtc8());
            }
            else
            {
                cmd.CommandText = "DELETE FROM fruit_machine_spins";
            }
            return cmd.ExecuteNonQuery();
        }
    }
}
