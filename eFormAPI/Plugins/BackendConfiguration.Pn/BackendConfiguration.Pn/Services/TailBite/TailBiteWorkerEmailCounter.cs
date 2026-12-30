// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

#nullable enable

namespace BackendConfiguration.Pn.Services.TailBite;

using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.eFormApi.BasePn.Abstractions;

public interface ITailBiteWorkerEmailCounter { Task<int> CountWorkersWithCallerEmailAsync(); }

public class TailBiteWorkerEmailCounter(IUserService userService, IEFormCoreService coreHelper) : ITailBiteWorkerEmailCounter
{
    public async Task<int> CountWorkersWithCallerEmailAsync()
    {
        var user = await userService.GetCurrentUserAsync();
        if (user is null || string.IsNullOrWhiteSpace(user.Email)) return 0;
        var sdk = (await coreHelper.GetCore()).DbContextHelper.GetDbContext();
        return await sdk.Workers.CountAsync(w => w.Email == user.Email && w.WorkflowState != Constants.WorkflowStates.Removed);
    }
}
