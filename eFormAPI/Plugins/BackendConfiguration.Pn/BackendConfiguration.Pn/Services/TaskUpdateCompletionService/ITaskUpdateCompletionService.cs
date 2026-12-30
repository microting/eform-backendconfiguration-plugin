// Copyright (c) 2007 - 2022 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

using System;
using System.Threading.Tasks;

namespace BackendConfiguration.Pn.Services.TaskUpdateCompletionService;

public interface ITaskUpdateCompletionService
{
    /// <summary>
    /// Registers a pending update for the given user. Must be called before sending the bus message.
    /// </summary>
    void Register(int userId);

    /// <summary>
    /// Signals that the update for the given user has been fully committed to the database.
    /// </summary>
    void Complete(int userId);

    /// <summary>
    /// Waits until the pending update for the given user completes, or until the timeout elapses.
    /// Returns immediately if no pending update is registered for the user.
    /// </summary>
    Task WaitForCompletionAsync(int userId, TimeSpan timeout);
}
