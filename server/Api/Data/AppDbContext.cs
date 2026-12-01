using Microsoft.EntityFrameworkCore;

namespace Api.Data;

public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();
    public DbSet<RiotAccount> RiotAccounts => Set<RiotAccount>();
    public DbSet<UserSession> UserSessions => Set<UserSession>();
    public DbSet<Invitation> Invitations => Set<Invitation>();
    public DbSet<UserPreset> UserPresets => Set<UserPreset>();
    public DbSet<Series> Series => Set<Series>();
    public DbSet<SeriesPlayer> SeriesPlayers => Set<SeriesPlayer>();
    public DbSet<DeckChampion> DeckChampions => Set<DeckChampion>();
    public DbSet<Ban> Bans => Set<Ban>();
    public DbSet<SpellToken> SpellTokens => Set<SpellToken>();
    public DbSet<Round> Rounds => Set<Round>();
    public DbSet<RoundAssignment> RoundAssignments => Set<RoundAssignment>();
    public DbSet<Observation> Observations => Set<Observation>();
    public DbSet<CapsuleWallet> CapsuleWallets => Set<CapsuleWallet>();
    public DbSet<CollectionItem> CollectionItems => Set<CollectionItem>();
    public DbSet<CapsuleDrop> CapsuleDrops => Set<CapsuleDrop>();
    public DbSet<PushSubscriptionEntity> PushSubscriptions => Set<PushSubscriptionEntity>();
    public DbSet<RelicFriend> RelicFriends => Set<RelicFriend>();
    public DbSet<BattleProfile> BattleProfiles => Set<BattleProfile>();
    public DbSet<RelicBattle> RelicBattles => Set<RelicBattle>();
    public DbSet<SeasonResult> SeasonResults => Set<SeasonResult>();
    public DbSet<MetaPatch> MetaPatches => Set<MetaPatch>();
    public DbSet<BossScore> BossScores => Set<BossScore>();
    public DbSet<PushLog> PushLogs => Set<PushLog>();
    public DbSet<BossRun> BossRuns => Set<BossRun>();

    /// <summary>Incrémente le jeton de concurrence des portefeuilles modifiés (stock, essence, roster…).</summary>
    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        foreach (var entry in ChangeTracker.Entries<CapsuleWallet>().Where(e => e.State == EntityState.Modified))
            entry.Entity.Version++;
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder builder)
    {
        builder.Properties<Enum>().HaveConversion<string>().HaveMaxLength(32);
    }

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<User>(e =>
        {
            e.ToTable("user");
            e.HasIndex(x => x.Email).IsUnique();
            e.Property(x => x.Email).HasMaxLength(256);
            e.Property(x => x.PasswordResetHash).HasMaxLength(64);
            e.Property(x => x.DisplayName).HasMaxLength(64);
        });
        b.Entity<UserSession>(e =>
        {
            e.ToTable("user_session");
            e.HasIndex(x => x.TokenHash).IsUnique();
            e.HasIndex(x => x.UserId);
            e.Property(x => x.TokenHash).HasMaxLength(64);
            e.Property(x => x.Label).HasMaxLength(64);
            e.Property(x => x.UserAgent).HasMaxLength(300);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<RiotAccount>(e =>
        {
            e.ToTable("riot_account");
            e.HasIndex(x => x.UserId).IsUnique();
            e.HasIndex(x => x.Puuid).IsUnique();
            e.HasIndex(x => x.RiotIdNormalized);
            e.HasOne(x => x.User).WithOne(u => u.RiotAccount).HasForeignKey<RiotAccount>(x => x.UserId);
            e.Ignore(x => x.RiotId);
        });

        b.Entity<UserPreset>(e =>
        {
            e.ToTable("user_preset");
            e.Property(x => x.Name).HasMaxLength(40);
            e.Property(x => x.Config).HasColumnType("jsonb");
            e.HasIndex(x => x.UserId);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<Invitation>(e =>
        {
            e.ToTable("invitation");
            e.Property(x => x.Config).HasColumnType("jsonb");
            e.HasOne(x => x.FromUser).WithMany().HasForeignKey(x => x.FromUserId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.ToUser).WithMany().HasForeignKey(x => x.ToUserId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.ToUserId, x.Status });
            e.HasIndex(x => x.GroupId);
        });

        b.Entity<Series>(e =>
        {
            e.ToTable("series", t =>
            {
                t.HasCheckConstraint("ck_series_best_of", "best_of IN (1,3,5,7,9,11)");
                t.HasCheckConstraint("ck_series_team_size", "team_size IN (1,2)");
            });
            e.Property(x => x.WinExpression).HasColumnType("jsonb");
            e.Property(x => x.LabConfig).HasColumnType("jsonb");
            e.HasMany(x => x.Players).WithOne(p => p.Series).HasForeignKey(p => p.SeriesId);
            e.HasMany(x => x.Rounds).WithOne(r => r.Series).HasForeignKey(r => r.SeriesId);
            e.HasMany(x => x.Bans).WithOne().HasForeignKey(x => x.SeriesId);
        });

        b.Entity<SeriesPlayer>(e =>
        {
            e.ToTable("series_player");
            e.Property(x => x.PoolSnapshot).HasColumnType("jsonb");
            e.HasIndex(x => new { x.SeriesId, x.Slot, x.Seat }).IsUnique();
            e.HasIndex(x => x.UserId);
            e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.RiotAccount).WithMany().HasForeignKey(x => x.RiotAccountId).OnDelete(DeleteBehavior.Restrict);
            e.HasMany(x => x.Deck).WithOne().HasForeignKey(x => x.SeriesPlayerId);
            e.HasMany(x => x.SpellTokens).WithOne().HasForeignKey(x => x.SeriesPlayerId);
        });

        b.Entity<DeckChampion>(e =>
        {
            e.ToTable("deck_champion");
            e.HasKey(x => new { x.SeriesPlayerId, x.ChampionId });
        });

        b.Entity<Ban>(e =>
        {
            e.ToTable("ban");
            e.HasIndex(x => new { x.SeriesId, x.ByPlayerId, x.ChampionId }).IsUnique();
        });

        b.Entity<SpellToken>(e =>
        {
            e.ToTable("spell_token");
            e.HasKey(x => new { x.SeriesPlayerId, x.SpellId });
        });

        b.Entity<Round>(e =>
        {
            e.ToTable("round");
            e.Property(x => x.WinningCondition).HasColumnType("jsonb");
            e.Property(x => x.LabState).HasColumnType("jsonb");
            e.HasIndex(x => new { x.SeriesId, x.Number, x.Attempt }).IsUnique();
            e.HasIndex(x => x.Status);
            e.HasMany(x => x.Assignments).WithOne().HasForeignKey(x => x.RoundId);
            e.HasMany(x => x.Observations).WithOne().HasForeignKey(x => x.RoundId);
        });

        b.Entity<RoundAssignment>(e =>
        {
            e.ToTable("round_assignment");
            e.HasKey(x => new { x.RoundId, x.PlayerId });
        });

        b.Entity<Observation>(e =>
        {
            e.ToTable("observation");
            e.Property(x => x.Payload).HasColumnType("jsonb");
            e.HasIndex(x => new { x.RoundId, x.ReportedByPlayerId, x.Type, x.EventId }).IsUnique();
        });

        b.Entity<CapsuleWallet>(e =>
        {
            e.ToTable("capsule_wallet", t =>
            {
                t.HasCheckConstraint("ck_capsule_wallet_stock", "stored >= 0 AND premium_stored >= 0 AND essence >= 0 AND since_epic >= 0 AND total_opened >= 0");
            });
            e.HasKey(x => x.UserId);
            e.Property(x => x.Version).IsConcurrencyToken();
            e.Property(x => x.Roster).HasColumnType("jsonb");
            e.Property(x => x.Teams).HasColumnType("jsonb");
            e.Property(x => x.ApologyOffer).HasColumnType("jsonb");
            e.HasOne<User>().WithOne().HasForeignKey<CapsuleWallet>(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<CollectionItem>(e =>
        {
            e.ToTable("collection_item", t => t.HasCheckConstraint("ck_collection_item_count", "count >= 1"));
            e.HasKey(x => new { x.UserId, x.Kind, x.ItemId });
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<CapsuleDrop>(e =>
        {
            e.ToTable("capsule_drop");
            e.HasIndex(x => new { x.UserId, x.OpenedAt });
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<RelicFriend>(e =>
        {
            e.ToTable("relic_friend", t => t.HasCheckConstraint("ck_relic_friend_not_self", "user_id <> friend_id"));
            e.HasKey(x => new { x.UserId, x.FriendId });
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.FriendId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<BattleProfile>(e =>
        {
            e.ToTable("battle_profile", t => t.HasCheckConstraint("ck_battle_profile_counts", "rating >= 0 AND wins >= 0 AND losses >= 0"));
            e.HasKey(x => x.UserId);
            e.HasIndex(x => x.Rating);
            e.Property(x => x.SeasonId).HasMaxLength(16);
            e.HasOne<User>().WithOne().HasForeignKey<BattleProfile>(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<RelicBattle>(e =>
        {
            e.ToTable("relic_battle", t => t.HasCheckConstraint("ck_relic_battle_not_self", "attacker_id <> defender_id"));
            e.Property(x => x.Result).HasColumnType("jsonb");
            e.HasIndex(x => new { x.AttackerId, x.CreatedAt });
            e.HasIndex(x => new { x.DefenderId, x.CreatedAt });
            e.Property(x => x.ShareCode).HasMaxLength(16);
            e.HasIndex(x => x.ShareCode).IsUnique();
            e.HasOne<User>().WithMany().HasForeignKey(x => x.AttackerId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.DefenderId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<SeasonResult>(e =>
        {
            e.ToTable("season_result");
            e.HasKey(x => new { x.UserId, x.SeasonId });
            e.Property(x => x.SeasonId).HasMaxLength(16);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<BossScore>(e =>
        {
            e.ToTable("boss_score");
            e.HasKey(x => new { x.WeekId, x.UserId });
            e.Property(x => x.WeekId).HasMaxLength(8);
            e.Property(x => x.Day).HasMaxLength(10);
            e.HasIndex(x => x.Paid);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<BossRun>(e =>
        {
            e.ToTable("boss_run");
            e.HasKey(x => x.Id);
            e.Property(x => x.WeekId).HasMaxLength(8);
            e.Property(x => x.Choices).HasMaxLength(32);
            e.Property(x => x.TeamA).HasColumnType("jsonb");
            e.Property(x => x.TeamB).HasColumnType("jsonb");
            e.HasIndex(x => new { x.UserId, x.Done });
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<PushLog>(e =>
        {
            e.ToTable("push_log");
            e.HasKey(x => x.Key);
            e.Property(x => x.Key).HasMaxLength(80);
        });

        b.Entity<MetaPatch>(e =>
        {
            e.ToTable("meta_patch");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasMaxLength(8);
            e.Property(x => x.Changes).HasColumnType("jsonb");
        });

        b.Entity<PushSubscriptionEntity>(e =>
        {
            e.ToTable("push_subscription");
            e.Property(x => x.Endpoint).HasMaxLength(1024);
            e.Property(x => x.P256dh).HasMaxLength(256);
            e.Property(x => x.Auth).HasMaxLength(128);
            e.HasIndex(x => x.Endpoint).IsUnique();
            e.HasIndex(x => x.UserId);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}
