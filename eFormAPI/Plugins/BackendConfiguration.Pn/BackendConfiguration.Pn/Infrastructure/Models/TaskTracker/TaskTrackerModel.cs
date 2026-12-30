// Copyright (c) 2007 - 2023 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Infrastructure.Models.TaskTracker;

using System;
using System.Collections.Generic;
using Enums;
using Microting.eFormApi.BasePn.Infrastructure.Models.Common;

/// <summary>
/// Represents a task tracker model.
/// </summary>
public class TaskTrackerModel
{
	/// <summary>
	/// Gets or sets the property of the task tracker model.
	/// </summary>
	public string Property { get; set; }

	/// <summary>
	/// Gets or sets the task name of the task tracker model.
	/// </summary>
	public string TaskName { get; set; }

	/// <summary>
	/// Gets or sets the tags of the task tracker model.
	/// </summary>
	public List<CommonTagModel> Tags { get; set; }
		= [];

	/// <summary>
	/// Gets or sets the workers of the task tracker model.
	/// </summary>
	public List<string> WorkerNames { get; set; }
		= [];

	public List<int> WorkerIds { get; set; }
		= [];

	/// <summary>
	/// Gets or sets the start time of the task tracker model.
	/// </summary>
	public DateTime StartTask { get; set; }

	/// <summary>
	/// Gets or sets the repeat type of the task tracker model.
	/// </summary>
	public RepeatType RepeatType { get; set; }

	/// <summary>
	/// Gets or sets the repeat interval in minutes of the task tracker model.
	/// </summary>
	public int RepeatEvery { get; set; }

	/// <summary>
	/// Gets or sets the deadline of the task tracker model.
	/// </summary>
	public DateTime DeadlineTask { get; set; }

	/// <summary>
	/// The compliance's own stored <c>Deadline</c>, which the #1300 future-task guard judges.
	/// <see cref="DeadlineTask"/> is the displayed date and is a day earlier for legacy rows (#1382).
	/// </summary>
	public DateTime ComplianceDeadline { get; set; }

	/// <summary>
	/// Gets or sets the next execution time of the task tracker model.
	/// </summary>
	public DateTime? NextExecutionTime { get; set; }

	/// <summary>
	/// Gets or sets a value indicating whether the task is expired or not.
	/// </summary>
	public bool TaskIsExpired { get; set; }

	/// <summary>
	/// Gets or sets the SDK case ID.
	/// </summary>
	public int SdkCaseId { get; set; }

	/// <summary>
	/// Gets or sets the template ID.
	/// </summary>
	public int TemplateId { get; set; }

	/// <summary>
	/// Gets or sets the property ID.
	/// </summary>
	public int PropertyId { get; set; }

	/// <summary>
	/// Gets or sets the compliance ID.
	/// </summary>
	public int ComplianceId { get; set; }

	/// <summary>
	/// Gets or sets the area ID.
	/// </summary>
	public int AreaId { get; set; }

	/// <summary>
	/// Gets or sets the area rule ID.
	/// </summary>
	public int AreaRuleId { get; set; }

    /// <summary>
    /// Gets or sets the area rule plan ID.
    /// </summary>
    public int AreaRulePlanId { get; set; }

    public List<TaskTrackerWeeksListModel> Weeks { get; set; }
		= [];

    public string SdkFolderName { get; set; }

    public bool CreatedInWizard { get; set; }

    public bool MovedToExpiredFolder { get; set; }
}