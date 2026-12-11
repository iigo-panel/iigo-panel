using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace IIGO.Data
{
    public enum AuditCategory
    {
        // Sign-in attempts, sign-outs and rejected API keys
        SignIn,
        // Changes a user makes to their own account: password, two-factor
        Account,
        // Changes made through the panel's pages
        Action,
        // Changes made through the API
        Api
    }

    public enum AuditActorType
    {
        User,
        ApiKey,
        Anonymous,
        System
    }

    /// <summary>
    /// One row of the audit log: who did what, from which address, and whether it worked.
    /// Rows older than <see cref="Services.AuditLogService.Retention"/> are deleted.
    /// </summary>
    [Table("AuditLog")]
    public class AuditLogEntry
    {
        [Key]
        public long Id { get; set; }

        // UTC
        public DateTime Timestamp { get; set; }

        [MaxLength(20)]
        public AuditCategory Category { get; set; }

        // Short description such as "Sign-in failed" or "Deleted site"
        [Required, MaxLength(100)]
        public string Action { get; set; } = "";

        // User name, API key name, or the user name typed into a failed sign-in
        [Required, MaxLength(256)]
        public string Actor { get; set; } = "";

        [MaxLength(20)]
        public AuditActorType ActorType { get; set; }

        [MaxLength(45)]
        public string? IpAddress { get; set; }

        // What the action was done to: a site, app pool, user, API path
        [MaxLength(500)]
        public string? Target { get; set; }

        [MaxLength(2000)]
        public string? Details { get; set; }

        public bool Succeeded { get; set; } = true;
    }
}
