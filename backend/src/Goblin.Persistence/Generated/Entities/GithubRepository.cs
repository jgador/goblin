using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace Goblin.Persistence.Entities;

[Table("github_repository")]
[Index("Name", Name = "github_repository_name_key", IsUnique = true)]
public partial class GithubRepository
{
    [Key]
    [Column("id")]
    public long Id { get; set; }

    [Column("connection_id")]
    public long ConnectionId { get; set; }

    [Column("name")]
    public string Name { get; set; } = null!;

    [Column("default_branch")]
    public string DefaultBranch { get; set; } = null!;

    [Column("project_base_branch")]
    public string? ProjectBaseBranch { get; set; }

    [Column("enabled")]
    public bool Enabled { get; set; }

    [ForeignKey("ConnectionId")]
    [InverseProperty("GithubRepositories")]
    public virtual GithubConnection Connection { get; set; } = null!;

    [InverseProperty("GitRepository")]
    public virtual ICollection<GitRepositorySetupMemory> GitRepositorySetupMemories { get; set; } = [];

    [InverseProperty("GitRepository")]
    public virtual ICollection<WorkItem> WorkItems { get; set; } = [];
}
