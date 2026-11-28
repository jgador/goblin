using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace Goblin.Persistence.Entities;

[Table("repository_operation")]
public partial class GitRepositoryOperation
{
    [Key]
    [Column("id")]
    public long Id { get; set; }

    [Column("attempt_id")]
    public long AttemptId { get; set; }

    [Column("kind")]
    public string Kind { get; set; } = null!;

    [Column("state")]
    public string State { get; set; } = null!;

    [Column("fingerprint")]
    public string Fingerprint { get; set; } = null!;

    [Column("commit_sha")]
    public string? CommitSha { get; set; }

    [Column("result_url")]
    public string? ResultUrl { get; set; }

    [Column("created_at")]
    public DateTime CreatedAt { get; set; }

    [Column("updated_at")]
    public DateTime UpdatedAt { get; set; }

    [Column("checkpoint_id")]
    public long? CheckpointId { get; set; }

    [Column("inspection_id")]
    public long? InspectionId { get; set; }

    [Column("open_draft")]
    public bool OpenDraft { get; set; }

    [ForeignKey("AttemptId")]
    [InverseProperty("GitRepositoryOperation")]
    public virtual ExecutionAttempt Attempt { get; set; } = null!;

    [ForeignKey("CheckpointId")]
    [InverseProperty("GitRepositoryOperations")]
    public virtual WorkspaceCheckpoint? Checkpoint { get; set; }
}
