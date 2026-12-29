/*
The MIT License (MIT)
Copyright (c) 2007 - 2026 Microting A/S
Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:
The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.
THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
*/

namespace BackendConfiguration.Pn.Services.PluginMenuSyncService;

using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Infrastructure.Models.Application.NavigationMenu;
using Microting.EformAngularFrontendBase.Infrastructure.Data;
using Microting.EformAngularFrontendBase.Infrastructure.Data.Entities.Menu;
using Microting.EformAngularFrontendBase.Infrastructure.Data.Entities.Permissions;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;

/// <summary>
/// Adds this plugin's new menu entries to an existing tenant (flutter-chemistry Plan E
/// ruling E-04). The host writes a plugin's MenuItem rows on first install only; at later
/// boots it adds a missing MenuTemplate but no MenuItem, so a new entry never reaches the
/// menu of a tenant that already has the plugin.
///
/// <para>Runs from <c>SeedDatabase</c> at every startup, which is before the host's own
/// startup menu pass (<c>LoadNavigationMenuEnabledPlugins</c>) in the same process.</para>
///
/// <para>The MenuTemplate is the "offered once" marker, keyed on its E2EId: an entry is
/// added only when the tenant has never had its template. The menu editor deletes
/// MenuItem rows and keeps templates, so an entry an admin deleted stays deleted, and a
/// group whose children were all deleted is not recreated for a later child either.
/// Nothing is written to PluginConfigurationValues (Plan D: a duplicate marker row there
/// takes the plugin down).</para>
///
/// <para>A group may replace a link with the same E2EId (the Halebid group replaced the single "Tail biting" link):
/// the tenant's link row is turned into the group in place, keeping its place, icon and security groups, and the new
/// children get the link's security groups. If the admin deleted that link, the group is not added.</para>
///
/// <para>A plugin without any template is a fresh install, which the host's full loader
/// owns later in the same boot, so the sync leaves it alone.</para>
///
/// <para>The row shapes copy the host's SimpleLinkLoader / IsNotSimpleLinkLoader
/// (eFormAPI.Web, which a plugin cannot reference), with two deliberate differences: a
/// new root entry goes to the end of the menu (max root position + 1), and
/// IsInternalLink keeps the entity default (true) because the model's false default is
/// one the host loaders ignore too.</para>
///
/// <para>Idempotent, not locked: each transaction re-checks the entry's template before
/// writing, so a retried attempt never duplicates. Two pods committing the same entry in
/// the same instant can still both add it (no lock: the database is Galera, which does not
/// replicate GET_LOCK, and a rollout runs the sync from one new pod). The cost is a
/// duplicate menu row the admin removes in the menu editor; nothing reads menu rows with
/// Single.</para>
/// </summary>
public class PluginMenuSyncService(BaseDbContext dbContext)
{
    /// <summary>
    /// Test seam: runs after the "is it missing" check and before the transaction, where a
    /// second process (or a retried attempt) can write the same rows first.
    /// </summary>
    internal Action? BeforeTransaction { get; set; }

    /// <summary>eFormAPI.Web.Hosting.Enums.PluginStatus.Enabled (host enum, not referenceable).</summary>
    private const int EnabledStatus = 2;

    /// <summary>
    /// Adds the missing entries of <paramref name="menu"/>, logs the E2EId of each menu
    /// item it wrote, and returns how many it wrote.
    /// </summary>
    public int Run(string pluginId, IReadOnlyList<PluginMenuItemModel> menu)
    {
        var plugin = dbContext.EformPlugins.AsNoTracking().FirstOrDefault(x => x.PluginId == pluginId);
        if (plugin is not { Status: EnabledStatus })
        {
            return 0;
        }

        var offered = dbContext.MenuTemplates.AsNoTracking()
            .Where(x => x.EformPluginId == plugin.Id)
            .Select(x => x.E2EId)
            .ToHashSet();
        if (offered.Count == 0)
        {
            return 0;
        }

        var added = new List<string>();
        foreach (var item in menu.OrderBy(x => x.Position))
        {
            if (item.Type == MenuItemTypeEnum.Link)
            {
                if (!offered.Contains(item.MenuTemplate.E2EId))
                {
                    added.AddRange(InTransaction(() =>
                    {
                        if (TemplateExists(item.MenuTemplate.E2EId, plugin.Id))
                        {
                            return [];
                        }

                        AddLink(item, plugin.Id, null, NextRootPosition());
                        return [item.E2EId];
                    }));
                }

                continue;
            }

            if (item.Type != MenuItemTypeEnum.Dropdown)
            {
                continue;
            }

            var links = item.ChildItems.Where(x => x.Type == MenuItemTypeEnum.Link).ToList();
            var missing = links.Where(x => !offered.Contains(x.MenuTemplate.E2EId)).OrderBy(x => x.Position).ToList();
            if (missing.Count == 0)
            {
                continue;
            }

            // A group whose own E2EId has a template was a link once (the old "Tail biting" entry): the tenant had
            // it, so the group counts as offered.
            var groupWasOffered = links.Count > missing.Count || offered.Contains(item.E2EId);
            added.AddRange(InTransaction(() => AddChildren(item, missing, plugin.Id, groupWasOffered)));
        }

        // Each E2EId, not just a count: a surprise (an old entry re-added on a tenant whose
        // template set never converged) must be visible in the boot log.
        added.ForEach(e2eId => Console.WriteLine($"PluginMenuSync added menu item {e2eId}"));
        return added.Count;
    }

    /// <summary>
    /// Gives each menu entry in <paramref name="icons"/> (E2EId to Material Symbols glyph) its icon, and returns how
    /// many rows it changed. PluginMenuItemModel carries no icon, so the host seeds every plugin entry without one.
    /// Only a row whose IconName was never set (null) gets the glyph: an icon an admin picked in the menu editor stays,
    /// and so does a row the editor saved without one. A child that carries its parent's E2EId is skipped: the editor
    /// copies a group's E2EId onto its children, and the group's glyph is not theirs. Runs at every startup after
    /// <see cref="Run"/>; on a fresh install the host adds the rows later in that boot, so they get their icon at the
    /// next startup.
    /// </summary>
    public int ApplyDefaultIcons(string pluginId, IReadOnlyDictionary<string, string> icons)
    {
        var plugin = dbContext.EformPlugins.AsNoTracking().FirstOrDefault(x => x.PluginId == pluginId);
        if (plugin is not { Status: EnabledStatus })
        {
            return 0;
        }

        var changed = 0;
        foreach (var (e2eId, icon) in icons)
        {
            // Selected first, then updated by id: MySQL refuses an UPDATE that reads its own table in a subquery.
            var ids = dbContext.MenuItems
                .Where(x => x.E2EId == e2eId && x.IconName == null && (x.ParentId == null || x.Parent.E2EId != e2eId))
                .Select(x => x.Id)
                .ToList();
            if (ids.Count == 0)
            {
                continue;
            }

            var rows = dbContext.MenuItems
                .Where(x => ids.Contains(x.Id) && x.IconName == null)
                .ExecuteUpdate(s => s.SetProperty(x => x.IconName, icon));
            if (rows > 0)
            {
                Console.WriteLine($"PluginMenuSync set icon {icon} on menu item {e2eId}");
            }

            changed += rows;
        }

        return changed;
    }

    /// <summary>Name of the host's built-in admin security group.</summary>
    internal const string AdminSecurityGroupName = "eForm admins";

    /// <summary>
    /// Hides the menu entries in <paramref name="e2eIds"/> from non-admins ONCE per tenant, and returns how many rows it
    /// changed. The host shows a menu row that has no security group to every user, and skips the filter for admins;
    /// so each row of these entries that has no security group gets the <see cref="AdminSecurityGroupName"/> group.
    /// <para>
    /// Once means: <paramref name="markerName"/> in the plugin's PluginConfigurationValues records that it ran, and while
    /// it is there no menu row is touched again - an admin who later clears or changes the security groups in the menu
    /// editor keeps that choice. The marker is written after the groups are applied (rows that already had a group
    /// count as handled), and also when the tenant has no admin security group, so there are no endless retries. It is
    /// NOT written while the entries have no menu row yet: on a fresh install the host adds the rows later in the same
    /// boot, so the next startup applies the group.
    /// </para>
    /// </summary>
    public int ApplyAdminOnlyOnce(string pluginId, IReadOnlyList<string> e2eIds, BackendConfigurationPnDbContext pluginDb,
        string markerName)
    {
        var plugin = dbContext.EformPlugins.AsNoTracking().FirstOrDefault(x => x.PluginId == pluginId);
        if (plugin is not { Status: EnabledStatus } || e2eIds.Count == 0
            || pluginDb.PluginConfigurationValues.AsNoTracking().Any(x => x.Name == markerName))
        {
            return 0;
        }

        var adminGroupId = dbContext.SecurityGroups.AsNoTracking()
            .Where(x => x.Name == AdminSecurityGroupName)
            .OrderBy(x => x.Id)
            .Select(x => (int?)x.Id)
            .FirstOrDefault();
        if (adminGroupId == null)
        {
            Console.WriteLine($"PluginMenuSync: no \"{AdminSecurityGroupName}\" security group; {string.Join(", ", e2eIds)} stay visible to every plugin user (not retried)");
            WriteMarker(pluginDb, markerName);
            return 0;
        }

        var wanted = e2eIds.ToList();
        var rows = dbContext.MenuItems.AsNoTracking()
            .Where(x => wanted.Contains(x.E2EId))
            .Select(x => new { x.Id, x.E2EId, HasGroup = dbContext.MenuItemSecurityGroups.Any(g => g.MenuItemId == x.Id) })
            .ToList();
        if (rows.Count == 0)
        {
            return 0;
        }

        var open = rows.Where(x => !x.HasGroup).ToList();
        if (open.Count > 0)
        {
            dbContext.MenuItemSecurityGroups.AddRange(open.Select(x =>
                new MenuItemSecurityGroup { MenuItemId = x.Id, SecurityGroupId = adminGroupId.Value }));
            dbContext.SaveChanges();
            open.ForEach(x => Console.WriteLine($"PluginMenuSync made menu item {x.E2EId} admin only"));
        }

        WriteMarker(pluginDb, markerName);
        return open.Count;
    }

    /// <summary>
    /// Makes sure every root entry of <paramref name="entries"/> (a link, or a group with its links) is in the menu,
    /// visible to <paramref name="securityGroupName"/> only, and that no menu entry with an E2EId in
    /// <paramref name="removeE2EIds"/> is left; all in ONE transaction, so a failure leaves the menu as it was and no
    /// row ever exists without its group (not even until the next restart).
    /// <para>
    /// A missing row is created with its MenuItemSecurityGroup row and its icon from <paramref name="icons"/>; a new root
    /// entry goes to the end of the root menu, in the order given; a page goes under its group at its own position. A
    /// MenuTemplate the tenant already has for a link is reused: the template is the "offered once" marker, so
    /// <see cref="Run"/> would skip the entry, and it can be left over from a half-done removal or the host's startup
    /// template pass. An existing row (found by E2EId; a group by E2EId and type, in any place the admin moved it to)
    /// is left as it is. Throws when the security group is missing; nothing is written then.
    /// </para>
    /// </summary>
    /// <param name="pluginId">The plugin's EformPlugins row id (the templates' EformPluginId).</param>
    public void EnsureAdminOnlyEntries(int pluginId, IReadOnlyList<PluginMenuItemModel> entries,
        IReadOnlyDictionary<string, string> icons, IReadOnlyList<string> removeE2EIds,
        MenuNameSuffix? suffix = null, string securityGroupName = AdminSecurityGroupName)
    {
        if (entries.Any(x => x.Type is not (MenuItemTypeEnum.Link or MenuItemTypeEnum.Dropdown)
                             || x.ChildItems.Any(c => c.Type != MenuItemTypeEnum.Link)))
        {
            throw new ArgumentException("Only links and groups of links can be made admin only", nameof(entries));
        }

        List<string> removed = [];
        var added = InTransaction(() =>
        {
            var groupId = dbContext.SecurityGroups
                              .Where(x => x.Name == securityGroupName)
                              .OrderBy(x => x.Id)
                              .Select(x => (int?)x.Id)
                              .FirstOrDefault()
                          ?? throw new InvalidOperationException($"No \"{securityGroupName}\" security group");
            removed = DeleteEntries(removeE2EIds);
            var written = new List<string>();
            foreach (var entry in entries)
            {
                if (entry.Type == MenuItemTypeEnum.Link)
                {
                    if (AddAdminOnlyLink(pluginId, entry, null, groupId, icons))
                    {
                        written.Add(entry.E2EId);
                    }

                    continue;
                }

                var parent = dbContext.MenuItems
                    .Where(x => x.E2EId == entry.E2EId && x.Type == MenuItemTypeEnum.Dropdown)
                    .OrderBy(x => x.Id)
                    .FirstOrDefault();
                if (parent == null)
                {
                    parent = new MenuItem
                    {
                        Name = "Dropdown",
                        E2EId = entry.E2EId,
                        Link = entry.Link,
                        Type = MenuItemTypeEnum.Dropdown,
                        Position = NextRootPosition(),
                        IconName = icons.GetValueOrDefault(entry.E2EId),
                        Translations = entry.Translations.Select(ToItemTranslation).ToList()
                    };
                    parent.MenuItemSecurityGroups.Add(new MenuItemSecurityGroup { SecurityGroupId = groupId });
                    dbContext.MenuItems.Add(parent);
                    dbContext.SaveChanges();
                    written.Add(entry.E2EId);
                }

                foreach (var child in entry.ChildItems.OrderBy(x => x.Position))
                {
                    if (AddAdminOnlyLink(pluginId, child, parent.Id, groupId, icons))
                    {
                        written.Add(child.E2EId);
                    }
                }
            }

            if (suffix != null)
            {
                AddSuffix(suffix);
            }

            return written;
        });
        removed.ForEach(e2eId => Console.WriteLine($"PluginMenuSync removed menu entry {e2eId}"));
        added.ForEach(e2eId => Console.WriteLine($"PluginMenuSync added admin-only menu item {e2eId}"));
    }

    /// <summary>
    /// Adds the link <paramref name="entry"/> with the security group <paramref name="securityGroupId"/>, at the end of
    /// the root menu (<paramref name="parentId"/> null) or under the group at the link's position, unless a menu item
    /// with its E2EId exists. Reuses the tenant's template for it. Returns whether it wrote the row.
    /// </summary>
    private bool AddAdminOnlyLink(int pluginId, PluginMenuItemModel entry, int? parentId, int securityGroupId,
        IReadOnlyDictionary<string, string> icons)
    {
        if (dbContext.MenuItems.Any(x => x.E2EId == entry.E2EId))
        {
            return false;
        }

        var template = dbContext.MenuTemplates
                           .Where(x => x.E2EId == entry.MenuTemplate.E2EId && x.EformPluginId == pluginId)
                           .OrderBy(x => x.Id)
                           .FirstOrDefault()
                       ?? AddTemplate(entry.MenuTemplate, pluginId);
        if (parentId != null)
        {
            MakeRoomAt(parentId.Value, entry.Position);
        }

        var item = new MenuItem
        {
            Name = entry.Name,
            E2EId = entry.E2EId,
            Link = entry.Link,
            Type = MenuItemTypeEnum.Link,
            Position = parentId == null ? NextRootPosition() : entry.Position,
            ParentId = parentId,
            IconName = icons.GetValueOrDefault(entry.E2EId),
            MenuTemplate = template,
            Translations = entry.Translations.Select(ToItemTranslation).ToList()
        };
        item.MenuItemSecurityGroups.Add(new MenuItemSecurityGroup { SecurityGroupId = securityGroupId });
        dbContext.MenuItems.Add(item);
        dbContext.SaveChanges();
        return true;
    }

    /// <summary>
    /// Keeps every menu item with <paramref name="e2eId"/> on exactly the <see cref="AdminSecurityGroupName"/> group;
    /// see <see cref="KeepOnlyAdminGroup(IReadOnlyCollection{string})"/>.
    /// </summary>
    public int KeepOnlyAdminGroup(string e2eId) => KeepOnlyAdminGroup([e2eId]);

    /// <summary>
    /// Keeps every menu item with an E2EId in <paramref name="e2eIds"/> on exactly the <see cref="AdminSecurityGroupName"/>
    /// group (R17-menu A, the compliance module's entries): any other group an admin added by hand in the menu editor
    /// is removed, and the admin group is added where it is missing. Returns how many rows it changed. Runs at every
    /// sync, unlike <see cref="ApplyAdminOnlyOnce"/>. No item, or no admin group (nothing is stripped then), is a no-op.
    /// </summary>
    public int KeepOnlyAdminGroup(IReadOnlyCollection<string> e2eIds)
    {
        var changed = 0;
        InTransaction(() =>
        {
            changed = 0;
            var adminGroupId = dbContext.SecurityGroups
                .Where(x => x.Name == AdminSecurityGroupName)
                .OrderBy(x => x.Id)
                .Select(x => (int?)x.Id)
                .FirstOrDefault();
            var items = dbContext.MenuItems.Where(x => e2eIds.Contains(x.E2EId)).Select(x => new { x.Id, x.E2EId })
                .ToList();
            if (adminGroupId == null || items.Count == 0)
            {
                return [];
            }

            var itemIds = items.Select(x => x.Id).ToList();
            var rows = dbContext.MenuItemSecurityGroups.Where(x => itemIds.Contains(x.MenuItemId)).ToList();
            var others = rows.Where(x => x.SecurityGroupId != adminGroupId).ToList();
            var linked = rows.Where(x => x.SecurityGroupId == adminGroupId).Select(x => x.MenuItemId).ToHashSet();
            var missing = itemIds.Where(id => !linked.Contains(id))
                .Select(id => new MenuItemSecurityGroup { MenuItemId = id, SecurityGroupId = adminGroupId.Value })
                .ToList();
            if (others.Count == 0 && missing.Count == 0)
            {
                return [];
            }

            dbContext.MenuItemSecurityGroups.RemoveRange(others);
            dbContext.MenuItemSecurityGroups.AddRange(missing);
            dbContext.SaveChanges();
            changed = others.Count + missing.Count;
            var touched = others.Select(x => x.MenuItemId).Concat(missing.Select(x => x.MenuItemId)).ToHashSet();
            return items.Where(x => touched.Contains(x.Id)).Select(x => x.E2EId).Distinct().ToList();
        }).ForEach(x => Console.WriteLine($"PluginMenuSync kept menu item {x} on the \"{AdminSecurityGroupName}\" group only"));
        return changed;
    }

    /// <summary>
    /// Deletes, in one transaction, every menu entry with an E2EId in <paramref name="e2eIds"/>: each menu item with
    /// such an E2EId or made from such a template, the pages under a deleted group, and every MenuTemplate with such
    /// an E2EId, with their translations, security-group and permission rows. Without the template the host's menu
    /// editor no longer offers the entry. A row an admin put under a deleted group moves to the root menu. Nothing to
    /// delete is not an error.
    /// </summary>
    /// <param name="stripSuffix">When given, the same transaction takes this suffix off the names it marks.</param>
    public void RemoveEntries(IReadOnlyCollection<string> e2eIds, MenuNameSuffix? stripSuffix = null) =>
        InTransaction(() =>
            {
                var removed = DeleteEntries(e2eIds);
                if (stripSuffix != null)
                {
                    RemoveSuffix(stripSuffix);
                }

                return removed;
            })
            .ForEach(id => Console.WriteLine($"PluginMenuSync removed menu entry {id}"));

    /// <summary>
    /// Gives the names of the entries <paramref name="suffix"/> covers their suffix, in its own transaction; see
    /// <see cref="MenuNameSuffix"/>. Idempotent: a name that already ends with its suffix is left.
    /// </summary>
    public void ApplySuffix(MenuNameSuffix suffix) =>
        InTransaction(() =>
        {
            AddSuffix(suffix);
            return [];
        });

    /// <summary>The covered entries' translations in the suffix's languages, tracked.</summary>
    private List<MenuItemTranslation> SuffixTranslations(MenuNameSuffix suffix)
    {
        var e2eIds = suffix.E2EIds.ToList();
        var links = suffix.Links.ToList();
        var locales = suffix.ByLocale.Keys.ToList();
        // By E2EId, by template, or by exact link (Link-type rows only, never a dropdown): the menu editor may give a
        // page it moved into a group the group's E2EId, with or without its template.
        return dbContext.MenuItemTranslations
            .Where(t => locales.Contains(t.LocaleName)
                        && (e2eIds.Contains(t.MenuItem.E2EId)
                            || (t.MenuItem.MenuTemplate != null && e2eIds.Contains(t.MenuItem.MenuTemplate.E2EId))
                            || (t.MenuItem.Type == MenuItemTypeEnum.Link && links.Contains(t.MenuItem.Link))))
            .ToList();
    }

    private void AddSuffix(MenuNameSuffix suffix)
    {
        var changed = SuffixTranslations(suffix)
            .Where(t => !string.IsNullOrEmpty(t.Name) && !t.Name.EndsWith(suffix.ByLocale[t.LocaleName], StringComparison.Ordinal))
            .ToList();
        changed.ForEach(t => t.Name += suffix.ByLocale[t.LocaleName]);
        dbContext.SaveChanges();
        if (changed.Count > 0)
        {
            Console.WriteLine($"PluginMenuSync marked {changed.Count} menu names as superseded");
        }
    }

    private void RemoveSuffix(MenuNameSuffix suffix)
    {
        var changed = SuffixTranslations(suffix)
            .Where(t => t.Name != null && t.Name.EndsWith(suffix.ByLocale[t.LocaleName], StringComparison.Ordinal))
            .ToList();
        changed.ForEach(t => t.Name = t.Name[..^suffix.ByLocale[t.LocaleName].Length]);
        dbContext.SaveChanges();
        if (changed.Count > 0)
        {
            Console.WriteLine($"PluginMenuSync restored {changed.Count} menu names");
        }
    }

    /// <summary><see cref="RemoveEntries"/> inside the caller's transaction; returns the E2EIds it found.</summary>
    private List<string> DeleteEntries(IReadOnlyCollection<string> e2eIds)
    {
        if (e2eIds.Count == 0)
        {
            return [];
        }

        var templates = dbContext.MenuTemplates.Where(x => e2eIds.Contains(x.E2EId)).Select(x => new { x.Id, x.E2EId })
            .ToList();
        var templateIds = templates.Select(x => x.Id).ToList();
        // Also an item made from one of the templates that carries another E2EId.
        var items = dbContext.MenuItems
            .Where(x => e2eIds.Contains(x.E2EId)
                        || (x.MenuTemplateId != null && templateIds.Contains(x.MenuTemplateId.Value)))
            .Select(x => new { x.Id, x.E2EId, x.ParentId })
            .ToList();
        if (items.Count == 0 && templates.Count == 0)
        {
            return [];
        }

        // Pages of a deleted group that are not ours (an admin put them there) move to the root menu.
        var itemIds = items.Select(x => x.Id).ToList();
        dbContext.MenuItems
            .Where(x => x.ParentId != null && itemIds.Contains(x.ParentId.Value) && !itemIds.Contains(x.Id))
            .ExecuteUpdate(s => s.SetProperty(x => x.ParentId, (int?)null));
        dbContext.MenuItemSecurityGroups.Where(x => itemIds.Contains(x.MenuItemId)).ExecuteDelete();
        dbContext.MenuItemTranslations.Where(x => itemIds.Contains(x.MenuItemId)).ExecuteDelete();
        // Pages before their groups (MenuItems.ParentId references MenuItems), wherever the admin moved the group.
        var left = items;
        while (left.Count > 0)
        {
            var leaves = left.Where(x => left.All(other => other.ParentId != x.Id)).Select(x => x.Id).ToList();
            if (leaves.Count == 0)
            {
                leaves = left.Select(x => x.Id).ToList(); // not a tree: no order can satisfy it, the FK reports it
            }

            dbContext.MenuItems.Where(x => leaves.Contains(x.Id)).ExecuteDelete();
            left = left.Where(x => !leaves.Contains(x.Id)).ToList();
        }

        dbContext.MenuTemplateTranslations.Where(x => templateIds.Contains(x.MenuTemplateId)).ExecuteDelete();
        dbContext.MenuTemplatePermissions.Where(x => templateIds.Contains(x.MenuTemplateId)).ExecuteDelete();
        dbContext.MenuTemplates.Where(x => templateIds.Contains(x.Id)).ExecuteDelete();
        return items.Select(x => x.E2EId).Concat(templates.Select(x => x.E2EId)).Distinct().ToList();
    }

    /// <summary>
    /// Inserts the marker row unless one exists, in one statement: PluginConfigurationValues.Name has no unique index,
    /// and a duplicate name makes BasePn's PluginConfigurationProvider throw at load (same pattern as
    /// CalendarConfigurationBackfillService).
    /// </summary>
    private static void WriteMarker(BackendConfigurationPnDbContext pluginDb, string markerName) =>
        pluginDb.Database.ExecuteSqlRaw(
            @"INSERT INTO `PluginConfigurationValues`
                  (`Name`, `Value`, `CreatedAt`, `UpdatedAt`, `Version`,
                   `WorkflowState`, `CreatedByUserId`, `UpdatedByUserId`)
              SELECT {0}, 'true', {1}, {1}, 1, {2}, 1, 0 FROM DUAL
              WHERE NOT EXISTS (
                  SELECT 1 FROM `PluginConfigurationValues` `existing`
                  WHERE `existing`.`Name` = {0})",
            markerName,
            DateTime.UtcNow,
            Microting.eForm.Infrastructure.Constants.Constants.WorkflowStates.Created);

    private List<string> AddChildren(PluginMenuItemModel group, List<PluginMenuItemModel> children, int pluginRowId,
        bool groupWasOffered)
    {
        // Re-checked inside the transaction: the "missing" decision was made before it, and a
        // retried attempt or a second process may have written some of these already.
        children = children.Where(x => !TemplateExists(x.MenuTemplate.E2EId, pluginRowId)).ToList();
        if (children.Count == 0)
        {
            return [];
        }

        // Any parent: the admin may have moved the group.
        var groupId = dbContext.MenuItems
            .Where(x => x.E2EId == group.E2EId && x.Type == MenuItemTypeEnum.Dropdown)
            .OrderBy(x => x.Id)
            .Select(x => (int?)x.Id)
            .FirstOrDefault();
        var written = new List<string>();
        var inheritedSecurityGroups = new List<int>();
        if (groupId == null && ConvertFormerLink(group, pluginRowId) is { } former)
        {
            // The tenant still has the link this group replaces: it becomes the group, and its pages are visible to
            // whoever saw the link.
            groupId = former;
            inheritedSecurityGroups = dbContext.MenuItemSecurityGroups.Where(x => x.MenuItemId == former)
                .Select(x => x.SecurityGroupId).ToList();
            written.Add(group.E2EId);
        }

        if (groupId == null)
        {
            if (groupWasOffered)
            {
                // The tenant had this group and the admin deleted it. The host's own
                // startup pass adds the new children's templates later in this boot,
                // so the menu editor still offers them.
                return written;
            }

            var newGroup = new MenuItem
            {
                Name = "Dropdown",
                E2EId = group.E2EId,
                Link = group.Link,
                Type = MenuItemTypeEnum.Dropdown,
                Position = NextRootPosition(),
                Translations = group.Translations.Select(ToItemTranslation).ToList()
            };
            dbContext.MenuItems.Add(newGroup);
            dbContext.SaveChanges();
            groupId = newGroup.Id;
            written.Add(newGroup.E2EId);
        }

        foreach (var child in children)
        {
            MakeRoomAt(groupId.Value, child.Position);
            var childId = AddLink(child, pluginRowId, groupId, child.Position);
            if (inheritedSecurityGroups.Count > 0)
            {
                dbContext.MenuItemSecurityGroups.AddRange(inheritedSecurityGroups.Select(securityGroupId =>
                    new MenuItemSecurityGroup { MenuItemId = childId, SecurityGroupId = securityGroupId }));
                dbContext.SaveChanges();
            }

            written.Add(child.E2EId);
        }

        return written;
    }

    /// <summary>
    /// The host's menu editor renumbers a group's children from 0, so a new child's position may
    /// already be taken; the host then breaks the tie by id and the new child lands after the one
    /// it should precede. When the position is taken, the children from it on move down by one.
    /// </summary>
    private void MakeRoomAt(int groupId, int position)
    {
        var siblings = dbContext.MenuItems.Where(x => x.ParentId == groupId);
        if (siblings.Any(x => x.Position == position))
        {
            siblings.Where(x => x.Position >= position)
                .ExecuteUpdate(s => s.SetProperty(x => x.Position, x => x.Position + 1));
        }
    }

    private bool TemplateExists(string e2eId, int pluginRowId) =>
        dbContext.MenuTemplates.Any(x => x.E2EId == e2eId && x.EformPluginId == pluginRowId);

    /// <summary>
    /// Turns the plugin's own link row that <paramref name="group"/> replaces (same E2EId, its template that E2EId) into
    /// the Dropdown row, in place: same id, parent, position, icon, names and security groups. Returns its id, or null
    /// when the tenant has no such row. A row an admin made (no template of this plugin) is never touched.
    /// </summary>
    private int? ConvertFormerLink(PluginMenuItemModel group, int pluginRowId)
    {
        var former = dbContext.MenuItems
            .Where(x => x.E2EId == group.E2EId && x.Type == MenuItemTypeEnum.Link
                        && x.MenuTemplate.E2EId == group.E2EId && x.MenuTemplate.EformPluginId == pluginRowId)
            .OrderBy(x => x.Id)
            .FirstOrDefault();
        if (former == null)
        {
            return null;
        }

        // The template stays: it is the "offered" marker, and the menu editor keeps offering it.
        former.Type = MenuItemTypeEnum.Dropdown;
        former.Name = "Dropdown";
        former.Link = group.Link;
        former.MenuTemplateId = null;
        dbContext.SaveChanges();
        return former.Id;
    }

    private int AddLink(PluginMenuItemModel item, int pluginRowId, int? parentId, int position)
    {
        var row = new MenuItem
        {
            Name = item.Name,
            E2EId = item.E2EId,
            Link = item.Link,
            Type = MenuItemTypeEnum.Link,
            Position = position,
            ParentId = parentId,
            MenuTemplate = AddTemplate(item.MenuTemplate, pluginRowId),
            Translations = item.Translations.Select(ToItemTranslation).ToList()
        };
        dbContext.MenuItems.Add(row);
        dbContext.SaveChanges();
        return row.Id;
    }

    private MenuTemplate AddTemplate(PluginMenuTemplateModel model, int pluginRowId)
    {
        var template = new MenuTemplate
        {
            Name = model.Name,
            E2EId = model.E2EId,
            DefaultLink = model.DefaultLink,
            EformPluginId = pluginRowId,
            Translations = model.Translations
                .Select(t => new MenuTemplateTranslation { Name = t.Name, LocaleName = t.LocaleName, Language = t.Language })
                .ToList()
        };
        foreach (var permission in model.Permissions)
        {
            // The host's SimpleLinkLoader: reuse the permission type by name, always a new Permission row.
            var type = dbContext.PermissionTypes.Local.FirstOrDefault(x => x.Name == permission.PermissionTypeName)
                       ?? dbContext.PermissionTypes.FirstOrDefault(x => x.Name == permission.PermissionTypeName)
                       ?? new PermissionType { Name = permission.PermissionTypeName };
            template.MenuTemplatePermissions.Add(new MenuTemplatePermission
            {
                Permission = new Permission
                {
                    PermissionName = permission.PermissionName,
                    ClaimName = permission.ClaimName,
                    PermissionType = type
                }
            });
        }

        dbContext.MenuTemplates.Add(template);
        return template;
    }

    private static MenuItemTranslation ToItemTranslation(PluginMenuTranslationModel t) =>
        new() { Name = t.Name, LocaleName = t.LocaleName, Language = t.Language };

    private int NextRootPosition() =>
        (dbContext.MenuItems.Where(x => x.ParentId == null).Max(x => (int?)x.Position) ?? 0) + 1;

    /// <summary>
    /// One menu entry (a link, or a group with its new children) per transaction, so a
    /// crash never leaves a template without its item: the template alone would mark the
    /// entry as offered and the sync would never add it. Inside the execution strategy
    /// because BaseDbContextFactory enables retry on failure; the change tracker is
    /// cleared so a retried attempt starts from what the database holds.
    /// </summary>
    private List<string> InTransaction(Func<List<string>> work)
    {
        BeforeTransaction?.Invoke();
        return dbContext.Database.CreateExecutionStrategy().Execute(() =>
        {
            dbContext.ChangeTracker.Clear();
            using var transaction = dbContext.Database.BeginTransaction();
            var written = work();
            transaction.Commit();
            return written;
        });
    }
}

/// <summary>
/// A suffix that marks menu entries as superseded while something is on (the compliance module's " (gammel)", M2):
/// the entries with an E2EId in <see cref="E2EIds"/> (or made from such a template), and the Link-type entries whose
/// Link is exactly one of <see cref="Links"/>, get, in each language of
/// <see cref="ByLocale"/>, that language's suffix after their name. Nothing is stored: turning it off takes one
/// trailing suffix off again, which gives back the exact name from before, an admin's own rename included, and keeps
/// an edit made in between, minus the suffix. A name that already ends with its suffix is never given a second one,
/// and an empty name stays empty. Position, parent, icon and security groups are never touched. The one name this
/// cannot give back is one that already ended with the suffix before it was turned on: off takes that suffix off too.
/// </summary>
public sealed record MenuNameSuffix(
    IReadOnlyCollection<string> E2EIds,
    IReadOnlyCollection<string> Links,
    IReadOnlyDictionary<string, string> ByLocale);
