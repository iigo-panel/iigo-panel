using Discord;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace IIGO.Data
{
    public class ApplicationDbContext(DbContextOptions<ApplicationDbContext> options) : IdentityDbContext<ApplicationUser>(options)
    {
        public DbSet<ConfigSetting> ConfigSetting { get; set; }
        public DbSet<AppPoolMonitoring> AppPoolMonitoring { get; set; }
        public DbSet<CertificateMonitoring> CertificateMonitoring { get; set; }
        public DbSet<NotificationSubscription> NotificationSubscription { get; set; }
        public DbSet<DomainStatus> DomainStatus { get; set; }
        public DbSet<RolePermission> RolePermission { get; set; }
        public DbSet<ApiKey> ApiKey { get; set; }
        public DbSet<WindowsUpdateCheck> WindowsUpdateCheck { get; set; }
        public DbSet<WindowsUpdate> WindowsUpdate { get; set; }
        public DbSet<AuditLogEntry> AuditLog { get; set; }

        protected override void OnModelCreating(ModelBuilder builder)
        {
            base.OnModelCreating(builder);

            builder.Entity<ApplicationUser>(b =>
            {
                b.ToTable("Users");
            });

            builder.Entity<IdentityUserClaim<string>>(b =>
            {
                b.ToTable("UserClaims");
            });

            builder.Entity<IdentityUserLogin<string>>(b =>
            {
                b.ToTable("UserLogins");
            });

            builder.Entity<IdentityUserToken<string>>(b =>
            {
                b.ToTable("UserTokens");
            });

            builder.Entity<IdentityRole>(b =>
            {
                b.ToTable("Roles");
            });

            builder.Entity<IdentityRoleClaim<string>>(b =>
            {
                b.ToTable("RoleClaims");
            });

            builder.Entity<IdentityUserRole<string>>(b =>
            {
                b.ToTable("UserRoles");
            });

            builder.Entity<RolePermission>(b =>
            {
                b.ToTable("RolePermissions");
                b.HasIndex(e => new { e.RoleId, e.Feature }).IsUnique();
            });

            builder.Entity<ApiKey>()
                .HasIndex(e => e.KeyHash)
                .IsUnique();

            builder.Entity<NotificationSubscription>()
                .HasIndex(e => new { e.Feature, e.ServiceIdentifier })
                .IsUnique();

            builder.Entity<ConfigSetting>()
                .HasIndex(e => e.SettingName)
                .IsUnique();

            builder.Entity<DomainStatus>()
                .Property(x => x.LastChecked)
                .HasDefaultValueSql("current_timestamp");

            builder.Entity<WindowsUpdateCheck>()
                .HasMany(e => e.Updates)
                .WithOne()
                .HasForeignKey(e => e.WindowsUpdateCheckId)
                .OnDelete(DeleteBehavior.Cascade);

            builder.Entity<AuditLogEntry>(b =>
            {
                b.Property(e => e.Category).HasConversion<string>();
                b.Property(e => e.ActorType).HasConversion<string>();
                b.HasIndex(e => e.Timestamp);
            });
        }
    }
}
