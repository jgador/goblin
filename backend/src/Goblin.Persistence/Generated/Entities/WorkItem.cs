using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace Goblin.Persistence.Entities;

[Table("work_item")]
[Index("GitRepositoryId", "UpdatedAt", "Id", Name = "work_item_project_updated", IsDescending = new[] { false, true, false })]
[Index("UpdatedAt", "Id", Name = "work_item_updated", IsDescending = new[] { true, false })]
public partial class WorkItem
{
    [Key]
    [Column("id")]
    public long Id { get; set; }

    [Column("title")]
    public string Title { get; set; } = null!;

    [Column("description")]
    public string Description { get; set; } = null!;

    [Column("state", TypeName = "jsonb")]
    public string State { get; set; } = null!;

    [Column("version")]
    public long Version { get; set; }

    [Column("status")]
    public string Status { get; set; } = null!;

    [Column("agent_id")]
    public long? AgentId { get; set; }

    [Column("created_at")]
    public DateTime CreatedAt { get; set; }

    [Column("updated_at")]
    public DateTime UpdatedAt { get; set; }

    [Column("repository_id")]
    public long? GitRepositoryId { get; set; }

    [ForeignKey("AgentId")]
    [InverseProperty("WorkItems")]
    public virtual Agent? Agent { get; set; }

    [InverseProperty("Work")]
    public virtual ICollection<Conversation> Conversations { get; set; } = [];

    [InverseProperty("Work")]
    public virtual ICollection<ExecutionAttempt> ExecutionAttempts { get; set; } = [];

    [InverseProperty("Work")]
    public virtual ICollection<ExternalMessage> ExternalMessages { get; set; } = [];

    [ForeignKey("GitRepositoryId")]
    [InverseProperty("WorkItems")]
    public virtual GithubRepository? GitRepository { get; set; }

    [InverseProperty("Work")]
    public virtual ICollection<GitRepositorySetupMemory> GitRepositorySetupMemories { get; set; } = [];

    [InverseProperty("Work")]
    public virtual ICollection<WorkCommand> WorkCommands { get; set; } = [];

    [InverseProperty("Work")]
    public virtual ICollection<WorkspaceCheckpoint> WorkspaceCheckpoints { get; set; } = [];

    [InverseProperty("Work")]
    public virtual WorkspaceSession? WorkspaceSession { get; set; }
}
