using System.Reflection;
using System.Xml.Linq;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NorthStar.Api.Admin.Controllers;

namespace NorthStar.Security.Tests;

/// <summary>
/// Enforces NorthStarRebuilt's Clean Architecture & Modular Monolith dependency boundaries
/// across all 40 production assemblies without requiring third-party reflection packages.
/// </summary>
public sealed class ModularArchitectureTests
{
    private static readonly string RepoRoot = FindRepoRoot();
    private static readonly IReadOnlyDictionary<string, ProjectNode> ProjectGraph = LoadProductionProjectGraph();

    [Fact]
    public void Production_solution_has_no_circular_project_dependencies()
    {
        var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var cycles = new List<string>();

        void Visit(string project, Stack<string> path)
        {
            if (visited.Contains(project)) return;
            if (!visiting.Add(project))
            {
                cycles.Add(string.Join(" -> ", path.Reverse().Append(project)));
                return;
            }

            path.Push(project);
            if (ProjectGraph.TryGetValue(project, out var node))
            {
                foreach (var dep in node.ProjectReferences)
                    Visit(dep, path);
            }
            path.Pop();

            visiting.Remove(project);
            visited.Add(project);
        }

        foreach (var name in ProjectGraph.Keys)
            Visit(name, new Stack<string>());

        Assert.Empty(cycles);
    }

    [Fact]
    public void Domain_projects_are_pure_and_have_zero_northstar_or_infrastructure_dependencies()
    {
        var forbiddenPackages = new[]
        {
            "Microsoft.EntityFrameworkCore",
            "Microsoft.AspNetCore",
            "MediatR",
            "FluentValidation",
            "Stripe",
            "StackExchange.Redis",
            "Elastic.Clients.Elasticsearch"
        };

        var domainProjects = ProjectGraph.Values.Where(p => p.Name.StartsWith("NorthStar.Domain.", StringComparison.Ordinal)).ToArray();
        Assert.NotEmpty(domainProjects);

        var violations = new List<string>();
        foreach (var domain in domainProjects)
        {
            foreach (var projRef in domain.ProjectReferences)
                violations.Add($"{domain.Name} must not reference project {projRef}.");

            foreach (var pkg in domain.PackageReferences)
            {
                if (forbiddenPackages.Any(f => pkg.StartsWith(f, StringComparison.OrdinalIgnoreCase)))
                    violations.Add($"{domain.Name} must not reference framework/infrastructure package {pkg}.");
            }
        }

        Assert.Empty(violations);
    }

    [Fact]
    public void Application_projects_never_depend_on_api_infrastructure_persistence_host_or_other_module_domains()
    {
        var forbiddenPackages = new[]
        {
            "Microsoft.EntityFrameworkCore",
            "Stripe.net",
            "StackExchange.Redis",
            "Elastic.Clients.Elasticsearch"
        };

        var appProjects = ProjectGraph.Values.Where(p => p.Name.StartsWith("NorthStar.Application.", StringComparison.Ordinal)).ToArray();
        Assert.NotEmpty(appProjects);

        var violations = new List<string>();
        foreach (var app in appProjects)
        {
            var module = app.Name["NorthStar.Application.".Length..];

            if (module == "Common" && app.ProjectReferences.Count > 0)
            {
                violations.Add($"NorthStar.Application.Common must have zero NorthStar project references (found: {string.Join(", ", app.ProjectReferences)}).");
            }

            foreach (var projRef in app.ProjectReferences)
            {
                if (projRef.StartsWith("NorthStar.Infrastructure.", StringComparison.Ordinal) ||
                    projRef.StartsWith("NorthStar.Persistence.", StringComparison.Ordinal) ||
                    projRef.StartsWith("NorthStar.Api.", StringComparison.Ordinal) ||
                    string.Equals(projRef, "NorthStarRebuilt", StringComparison.Ordinal))
                {
                    violations.Add($"{app.Name} violates layer direction by referencing {projRef}.");
                }

                if (projRef.StartsWith("NorthStar.Domain.", StringComparison.Ordinal))
                {
                    var domainModule = projRef["NorthStar.Domain.".Length..];
                    if (!string.Equals(domainModule, module, StringComparison.Ordinal))
                        violations.Add($"{app.Name} violates modular boundary by referencing foreign domain {projRef}.");
                }
            }

            foreach (var pkg in app.PackageReferences)
            {
                if (forbiddenPackages.Any(f => pkg.StartsWith(f, StringComparison.OrdinalIgnoreCase)))
                    violations.Add($"{app.Name} must not directly reference infrastructure package {pkg}.");
            }
        }

        Assert.Empty(violations);
    }

    [Fact]
    public void Api_projects_only_depend_on_api_common_and_their_own_application_layer()
    {
        var apiProjects = ProjectGraph.Values
            .Where(p => p.Name.StartsWith("NorthStar.Api.", StringComparison.Ordinal) && p.Name != "NorthStar.Api.Common")
            .ToArray();
        Assert.NotEmpty(apiProjects);

        var violations = new List<string>();
        foreach (var api in apiProjects)
        {
            var module = api.Name["NorthStar.Api.".Length..];
            var allowed = new HashSet<string>(StringComparer.Ordinal)
            {
                "NorthStar.Api.Common",
                $"NorthStar.Application.{module}"
            };

            foreach (var projRef in api.ProjectReferences)
            {
                if (!allowed.Contains(projRef))
                    violations.Add($"{api.Name} must only reference NorthStar.Api.Common and NorthStar.Application.{module}, but references {projRef}.");
            }
        }

        Assert.Empty(violations);
    }

    [Fact]
    public void Persistence_and_infrastructure_projects_remain_isolated_to_their_own_module()
    {
        var violations = new List<string>();

        foreach (var persistence in ProjectGraph.Values.Where(p => p.Name.StartsWith("NorthStar.Persistence.", StringComparison.Ordinal)))
        {
            var module = persistence.Name["NorthStar.Persistence.".Length..];
            var allowed = new HashSet<string>(StringComparer.Ordinal)
            {
                $"NorthStar.Application.{module}",
                $"NorthStar.Domain.{module}"
            };

            foreach (var projRef in persistence.ProjectReferences)
            {
                if (!allowed.Contains(projRef))
                    violations.Add($"{persistence.Name} violates module isolation by referencing {projRef}.");
            }
        }

        foreach (var infra in ProjectGraph.Values.Where(p => p.Name.StartsWith("NorthStar.Infrastructure.", StringComparison.Ordinal)))
        {
            var module = infra.Name["NorthStar.Infrastructure.".Length..];
            var allowed = new HashSet<string>(StringComparer.Ordinal)
            {
                $"NorthStar.Persistence.{module}",
                $"NorthStar.Application.{module}",
                "NorthStar.Application.Common"
            };

            foreach (var projRef in infra.ProjectReferences)
            {
                if (!allowed.Contains(projRef))
                    violations.Add($"{infra.Name} violates module isolation by referencing {projRef}.");
            }
        }

        Assert.Empty(violations);
    }

    [Fact]
    public void Compiled_domain_assemblies_have_zero_northstar_or_ef_core_references()
    {
        var hostAssembly = Assembly.Load("NorthStarRebuilt");
        var domainAssemblies = hostAssembly.GetReferencedAssemblies()
            .Select(Assembly.Load)
            .SelectMany(a => a.GetReferencedAssemblies().Prepend(a.GetName()))
            .DistinctBy(n => n.Name)
            .Where(n => n.Name is not null && n.Name.StartsWith("NorthStar.Domain.", StringComparison.Ordinal))
            .Select(Assembly.Load)
            .ToArray();

        Assert.NotEmpty(domainAssemblies);

        var violations = new List<string>();
        foreach (var asm in domainAssemblies)
        {
            foreach (var referenced in asm.GetReferencedAssemblies())
            {
                var name = referenced.Name ?? string.Empty;
                if (name.StartsWith("NorthStar.", StringComparison.Ordinal) ||
                    name.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal) ||
                    name.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal))
                {
                    violations.Add($"Compiled assembly {asm.GetName().Name} references forbidden assembly {name}.");
                }
            }
        }

        Assert.Empty(violations);
    }

    [Fact]
    public void All_admin_api_controllers_require_authorization_and_disable_response_caching()
    {
        var adminAssembly = typeof(AdminAuditController).Assembly;
        var controllers = adminAssembly.GetTypes()
            .Where(t => !t.IsAbstract && typeof(ControllerBase).IsAssignableFrom(t))
            .ToArray();

        Assert.NotEmpty(controllers);

        var violations = new List<string>();
        foreach (var controller in controllers)
        {
            if (controller.GetCustomAttribute<AuthorizeAttribute>() is null)
                violations.Add($"{controller.Name} is missing class-level [Authorize] attribute.");

            var cacheAttr = controller.GetCustomAttribute<ResponseCacheAttribute>();
            if (cacheAttr is null || !cacheAttr.NoStore)
                violations.Add($"{controller.Name} is missing [ResponseCache(NoStore = true, ...)].");
        }

        Assert.Empty(violations);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "NorthStarRebuilt.slnx")))
                return dir.FullName;
            dir = dir.Parent;
        }

        throw new InvalidOperationException("Could not locate NorthStarRebuilt.slnx from test output directory.");
    }

    private static Dictionary<string, ProjectNode> LoadProductionProjectGraph()
    {
        var srcRoot = Path.Combine(RepoRoot, "src");
        var nodes = new Dictionary<string, ProjectNode>(StringComparer.OrdinalIgnoreCase);

        foreach (var csproj in Directory.EnumerateFiles(srcRoot, "*.csproj", SearchOption.AllDirectories))
        {
            var doc = XDocument.Load(csproj);
            var name = Path.GetFileNameWithoutExtension(csproj);
            var projRefs = doc.Descendants("ProjectReference")
                .Select(e => e.Attribute("Include")?.Value)
                .Where(v => !string.IsNullOrWhiteSpace(v))
                .Select(v => Path.GetFileNameWithoutExtension(v!))
                .ToArray();
            var pkgRefs = doc.Descendants("PackageReference")
                .Select(e => e.Attribute("Include")?.Value)
                .Where(v => !string.IsNullOrWhiteSpace(v))
                .Cast<string>()
                .ToArray();

            nodes[name] = new ProjectNode(name, projRefs, pkgRefs);
        }

        return nodes;
    }

    private sealed record ProjectNode(
        string Name,
        IReadOnlyList<string> ProjectReferences,
        IReadOnlyList<string> PackageReferences);
}
