# Adhoc M6 endpoint coverage matrix (p1-s0-02)

One row per Adhoc REST action and per Adhoc / Settings gRPC RPC. Three columns: permission refused, happy path (asserts the stored effect), validation error. A cell names the test, or "n/a" with the reason.

Abbreviations (all in this folder): **R** = `AdhocRestEndpointMatrixTests`, **G** = `AdhocGrpcEndpointMatrixTests`, **OC** = `AdhocGrpcOldClientTests`, **SEEN** = `AdhocGrpcSeenTests`, **RE** = `AdhocGrpcReassignTests`, **AF** = `AdhocAccessFilterTests`, **FS** = `AdhocFolderServiceTests`, **UP** = `AdhocUserPrefsServiceTests`, **KPI** = `AdhocKpiServiceTests`, **PT** = `SettingsGrpcServicePushTokenTests`, **SP** = `SettingsGrpcServiceUserPrefsTests`, **CT** = `BackendConfiguration.Pn.Test/Controllers/AdhocControllerTests` (faked service).

Status mapping pinned here: REST answers a refusal as HTTP 200 with `success=false`, except `kpis` and `admin/*` (403) and `GET photos/{id}` (Forbid / NotFound). The class-level plugin policy and the `AdhocAccessFilter` (403 for a web user with no Adhoc role while access is enforced) apply to every route of the task and folder controllers: `R.EveryRestController_RequiresThePluginAccessPolicy`, `R.TaskAndFolderControllers_RunTheAdhocAccessFilter_PrefsDoNot`, AF.

"Stranger" = a real non-leader on the property who neither created nor received the task. "Outsider" = a worker without the property.

## REST: AdhocController

| Route | Permission refused | Happy path | Validation |
|---|---|---|---|
| GET me | n/a: the filter answers 403 (AF); the action reports role none (`R.Me_NoRole_AnswersRoleNone_NotAnError`) | `R.Me_Leader_ReportsRoleAndProperty` | n/a: no input |
| GET kpis | `R.Kpis_Employee_Is403`, `R.Kpis_LeaderAsksForAnotherProperty_Is403` | `R.Kpis_LeaderOnOwnProperty_AnswersTheFigures`, KPI | `R.Kpis_FromAfterTo_Is400`, KPI |
| POST index | `R.Index_Employee_SeesNothingOfSomeoneElsesTask` (scoped, not refused) | `R.Index_Leader_ListsTheTask` | n/a: filters are optional and nothing is refused |
| POST history/index | `R.HistoryIndex_Employee_SeesNothingOfSomeoneElsesTask` | `R.HistoryIndex_Leader_ListsTheDoneTask` | n/a: filters are optional and nothing is refused |
| POST {id}/copy | `R.Copy_Employee_IsRefused_AndNothingIsCopied` | `R.Copy_Leader_StoresASecondTask` | `R.Copy_UnknownId_IsRefused` |
| GET {id} | `R.GetTask_Employee_IsRefused` | `R.GetTask_Leader_ReturnsTheTask` | `R.GetTask_UnknownId_IsRefused` |
| POST (create) | `R.Create_WithNoRoleOnTheProperty_IsRefused_AndNothingIsStored` | `R.Create_Employee_StoresTheTaskWithItsCreator` | `R.Create_AreaOfAnotherProperty_IsRefused`. **Empty title is accepted (see Findings).** |
| PUT {id} | `R.Update_Employee_IsRefused_AndTheTitleIsKept` | `R.Update_Leader_StoresTheNewTitle` | `R.Update_UnknownId_IsRefused` |
| POST {id}/dispatch | `R.Dispatch_Employee_IsRefused_AndTheTaskStaysInToDistribute` | `R.Dispatch_Leader_MovesTheTaskToNew_WithTheRecipient` | `R.Dispatch_NoRecipients_IsRefused_AndTheTaskStaysInToDistribute` |
| POST {id}/reassign | `R.Reassign_Employee_IsRefused_AndTheRecipientsStay` | `R.Reassign_Leader_ReplacesTheRecipients` | `R.Reassign_NoRecipients_IsRefused_AndTheRecipientsStay` |
| POST {id}/completed | `R.SetCompleted_Employee_IsRefused_AndTheTaskStaysOpen` | `R.SetCompleted_Leader_StoresCompletion` | `R.SetCompleted_UnknownId_IsRefused` |
| POST {id}/archive | `R.Archive_Employee_IsRefused` | `R.Archive_Leader_StoresArchivedAt` | `R.Archive_UnknownId_IsRefused` |
| POST {id}/restore | `R.Restore_Employee_IsRefused_AndTheTaskStaysArchived` | `R.Restore_Leader_ClearsArchivedAt` | `R.Restore_ATaskThatIsNotArchived_IsRefusedAsAnInvalidTransition` |
| POST {id}/reopen | `R.Reopen_Employee_IsRefused_AndTheTaskStaysDone` | `R.Reopen_Leader_ClearsCompletion` | `R.Reopen_ATaskThatIsOpen_IsRefusedAsAnInvalidTransition` |
| DELETE {id} | `R.Delete_Employee_IsRefused_AndTheRowStays` | `R.Delete_Leader_RemovesTheTask` | `R.Delete_UnknownId_IsRefused` |
| POST {id}/comments | `R.AddComment_Employee_IsRefused_AndNoCommentIsStored` | `R.AddComment_Leader_StoresTheComment` | `R.AddComment_ClientRequestIdTooLong_IsRefused_AndNoCommentIsStored` |
| GET properties | n/a: scoped, an unreachable property is simply absent (`R.ListProperties_NoRole_SeesNone_Leader_SeesOwn`) | same test | n/a: no input |
| GET areas | `R.ListAreas_NoRole_IsRefused` | `R.ListAreas_Employee_ListsTheAreasOfItsProperty` | `R.ListAreas_UnknownProperty_IsRefused` |
| POST areas | `R.CreateAreas_NoRole_IsRefused_AndNothingIsStored` | `R.CreateAreas_Leader_StoresTrimmedNames_SkippingBlanksAndDuplicates` | `R.CreateAreas_UnknownProperty_IsRefused` |
| PUT areas/{id} | `R.RenameArea_NoRole_IsRefused_AndTheNameStays` | `R.RenameArea_Leader_StoresTheNewName` | `R.RenameArea_EmptyName_IsRefused` |
| DELETE areas/{id} | `R.DeleteArea_NoRole_IsRefused_AndTheAreaStays` | `R.DeleteArea_Leader_RemovesTheArea` | `R.DeleteArea_UnknownId_IsRefused` |
| GET workers | `R.ListWorkers_NoRoleOnTheProperty_IsRefused` | `R.ListWorkers_Leader_ListsTheWorkersOfTheProperty` | `R.ListWorkers_UnknownProperty_IsRefused` |
| GET groups | `R.ListGroups_NoRole_IsRefused` | `R.ListGroups_Leader_AnswersTheGroupsOfTheProperty` | `R.ListGroups_UnknownProperty_IsRefused` |
| GET rules | `R.GetRules_NoRole_IsRefused` | `R.GetRules_Employee_ReadsTheRule_DefaultOff` | n/a: no input |
| PUT rules/submit_only | `R.UpdateSubmitOnlyRule_Employee_IsRefused_AndTheRuleStaysOff` | `R.UpdateSubmitOnlyRule_Leader_StoresTheRule` | `R.UpdateSubmitOnlyRule_EnabledForNobody_IsRefused_AndTheRuleStaysOff` |
| GET tags | n/a: every Adhoc role reads the shared labels | `R.ListTags_Employee_ListsTheSharedLabels` | n/a: no input |
| POST tags | `R.CreateTag_Employee_IsRefused_AndNothingIsStored` | `R.CreateTag_Leader_StoresTheLabel` | `R.CreateTag_EmptyName_IsRefused` |
| PUT tags/{id} | `R.RenameTag_Employee_IsRefused_AndTheNameStays` | `R.RenameTag_Leader_StoresTheNewName` | `R.RenameTag_UnknownId_IsRefused` |
| DELETE tags/{id} | `R.DeleteTag_Employee_IsRefused_AndTheTagStays` | `R.DeleteTag_Leader_RemovesTheTag` | `R.DeleteTag_UnknownId_IsRefused` |
| POST {id}/photos | `R.UploadPhoto_Employee_IsRefused_AndNoPhotoIsStored` | `R.UploadPhoto_Leader_StoresThePhotoRow_AndTheBlob` | `R.UploadPhoto_EmptyFile_IsRefused_AndNothingIsStored` |
| DELETE {id}/photos/{photoId} | `R.RemovePhoto_Employee_IsRefused_AndThePhotoStays` | `R.RemovePhoto_Leader_RemovesThePhotoRow` | `R.RemovePhoto_UnknownPhoto_IsRefused` |
| GET photos/{photoId} | `R.GetPhoto_Employee_IsForbidden` | `R.GetPhoto_Leader_ReturnsTheStoredBytes` | `R.GetPhoto_UnknownId_IsNotFound` |
| POST admin/backfill-deadlines | `R.Admin_NonOwner_Is403_ForBothRoutes`, CT | `R.Admin_Owner_RunsBothRoutes_DryRunByDefault`, AdhocAdminServiceTests | n/a: only the dryRun flag |
| POST admin/resync-status | same as above | same as above | n/a: only the dryRun flag |
| POST admin/legacy-migration | `R.LegacyMigration_NonOwner_Is403_ForPostAndGet_AndNothingIsWritten` | `R.LegacyMigration_Owner_PostWritesTheRequestRow_GetReturnsTheStatus_DryRunByDefault`, AdhocLegacyMigrationWorkerTests | n/a: a missing body means dry run |
| GET admin/legacy-migration | same as above | same as above | n/a: no input |

## REST: AdhocFoldersController

| Route | Permission refused | Happy path | Validation |
|---|---|---|---|
| GET folders | `R.GetFolders_NoRole_IsRefused` | `R.GetFolders_Employee_ListsTheTree`, FS | n/a: no input |
| GET folders/summary | `R.GetFolderSummary_NoRole_IsRefused` | `R.GetFolderSummary_Leader_CountsOpenTasks` | n/a: no input |
| POST folders | `R.CreateFolder_Employee_IsRefused_AndNothingIsStored` | `R.CreateFolder_Leader_StoresTheFolder` | `R.CreateFolder_EmptyName_IsRefused` |
| PUT folders/{id} | `R.RenameFolder_Employee_IsRefused_AndTheNameStays` | `R.RenameFolder_Leader_StoresTheNewName` | `R.RenameFolder_EmptyName_IsRefused` |
| DELETE folders/{id} | `R.DeleteFolder_Employee_IsRefused_AndTheFolderStays` | `R.DeleteFolder_Leader_RemovesIt_AndDryRunChangesNothing` | `R.DeleteFolder_UnknownId_IsRefused` |
| POST folders/{id}/move | `R.MoveFolder_Employee_IsRefused_AndTheParentStays` | `R.MoveFolder_Leader_StoresTheNewParent` | `R.MoveFolder_IntoItself_IsRefused` |
| POST tasks/move | `R.MoveTasks_Employee_IsRefused_AndTheTaskStaysUnfiled` | `R.MoveTasks_Leader_FilesTheTask` | `R.MoveTasks_UnknownTask_IsRefused_AndNothingMoves` |

## REST: AdhocNotificationPrefsController

| Route | Permission refused | Happy path | Validation |
|---|---|---|---|
| GET notification-prefs | n/a: any plugin user reads their own row; the plugin policy is `R.EveryRestController_RequiresThePluginAccessPolicy`; own row only: UP | `R.PrefsGet_NoRow_AnswersTheDefault_AnyPluginUser` | n/a: no input |
| PUT notification-prefs | same as above | `R.PrefsPut_StoresTheCallersOwnMode_AndLeavesAnotherUsersAlone` | `R.PrefsPut_UnknownMode_Is400_AndNothingIsStored` |

## gRPC: AdhocGrpc (new client, access enforced; refusal = PERMISSION_DENIED, except MarkSeen = NOT_FOUND)

| RPC | Permission refused | Happy path | Validation |
|---|---|---|---|
| GetCurrentWorker | n/a: any signed-in worker; an unresolvable caller is UNAUTHENTICATED (AdhocGrpcServiceMappingTests) | OC `GetCurrentWorker_EmptyRequest_...` | n/a: empty request |
| ListTasks | `G.ListTasks_Outsider_SeesNothing_AStrangerOnTheProperty_AlsoNothing` (scoped, not refused) | OC `ListTasks_*` | n/a: property_id is an optional filter; unparseable is ignored (`G.ListTasks_NonNumericPropertyId_IsIgnoredAsNoFilter`) |
| GetTask | `G.GetTask_Stranger_IsPermissionDenied` | `G.GetTask_Recipient_ReturnsTheTask` | `G.GetTask_UnknownId_IsNotFound_AndNonNumericIsInvalidArgument` |
| CreateTask | OC `CreateTask_WithoutPropertyAccess_IsPermissionDenied` (old client), `G.CreateTask_NewClientOutsider_IsPermissionDenied_AndNothingIsStored` (enforced) | OC `CreateTask_AppDraft_...` | `G.CreateTask_AreaOfAnotherProperty_IsInvalidArgument_AndNothingIsStored`, `G.CreateTask_NonNumericPropertyId_IsInvalidArgument`. **Empty title accepted (Findings).** |
| UpdateTask | `G.UpdateTask_NewClientStranger_IsPermissionDenied_AndTheTitleStays` | OC `UpdateTask_ByCreator_...` | `G.UpdateTask_UnknownId_IsNotFound_AndNonNumericIsInvalidArgument` |
| SetCompleted | `G.SetCompleted_Stranger_IsPermissionDenied_AndTheTaskStaysOpen` | OC `SetCompleted_ByAssignee_...` | `G.SetCompleted_UnknownId_IsNotFound_AndNonNumericIsInvalidArgument` |
| Archive | OC `ArchiveReopenDelete_ByNonCreator_ArePermissionDenied`, `G.Archive_Stranger_IsPermissionDenied_NewClientToo` | OC `ArchiveThenReopen_ByCreator_...` | `G.ArchiveReopenDelete_UnknownId_IsNotFound_AndNonNumericIsInvalidArgument` |
| Reopen | `G.Reopen_NewClientStranger_IsPermissionDenied_AndTheTaskStaysDone` (OC covers the old client) | OC `ArchiveThenReopen_ByCreator_...` | `G.ArchiveReopenDelete_...` |
| Delete | OC `ArchiveReopenDelete_ByNonCreator_...`, `G.Archive_Stranger_...` | OC `Delete_ByCreator_RemovesTheTask_...` | OC `Delete_...` repeat is NOT_FOUND; `G.ArchiveReopenDelete_...` |
| AddComment | `G.AddComment_Stranger_IsPermissionDenied_AndNothingIsStored` | OC `AddComment_ByAssignee_...` | `G.AddComment_UnknownId_IsNotFound_ClientRequestIdTooLongIsInvalidArgument` |
| ListProperties | n/a: scoped (`G.ListProperties_Outsider_SeesNone_Leader_SeesOwn`) | OC `ListProperties_EmptyRequest_...` | n/a: no input |
| ListAreas | `G.ListAreas_Outsider_IsPermissionDenied` | OC `ListAreas_ForAProperty_...` | `G.ListAreas_NonNumericPropertyId_IsInvalidArgument` |
| ListWorkers | `G.ListWorkers_Outsider_IsPermissionDenied` | OC `ListWorkers_ForAProperty_...` | `G.ListWorkers_NonNumericPropertyId_IsInvalidArgument` |
| ListTags | n/a: every worker lists the shared labels | OC `Tags_ListCreateRenameDelete_...`, `G.Tags_NewClientLeader_CreateRenameDelete_AndValidation` | n/a: no input |
| CreateTag | `G.CreateTag_NewClientEmployee_IsPermissionDenied_AndNothingIsStored` | `G.Tags_NewClientLeader_...` | `G.Tags_NewClientLeader_...` (blank name INVALID_ARGUMENT) |
| RenameTag | `G.Tags_NewClientLeader_...` (stranger) | `G.Tags_NewClientLeader_...` | `G.Tags_NewClientLeader_...` (unknown NOT_FOUND) |
| DeleteTag | `G.Tags_NewClientLeader_...` (stranger) | `G.Tags_NewClientLeader_...` | `G.Tags_NewClientLeader_...` (unknown NOT_FOUND, non-numeric INVALID_ARGUMENT) |
| UploadPhoto | `G.UploadPhoto_Stranger_IsPermissionDenied_AndNothingIsStored` | OC `UploadPhoto_ThenGetPhoto_...` | `G.UploadPhoto_EmptyStream_NoMeta_NoBytes_NonNumericTask_AreInvalidArgument`, `G.UploadPhoto_UnknownTask_IsNotFound` |
| GetPhoto | `G.GetPhoto_Stranger_IsPermissionDenied_UnknownIsNotFound_NonNumericIsInvalidArgument` | OC `UploadPhoto_ThenGetPhoto_...` | same G test |
| Reassign | `G.Reassign_Stranger_IsPermissionDenied_AndTheRecipientsStay` | RE `Reassign_RoundTrip_NewClient` | `G.Reassign_NoRecipients_IsInvalidArgument_UnknownTaskIsNotFound`, RE `Reassign_OnToDistribute_...` |
| MarkSeen | `G.MarkSeen_Stranger_IsNotFound_NeverPermissionDenied_...` (K2), SEEN `MarkSeen_NoLongerVisible_IsNotFound_...` | SEEN `MarkSeen_ThenListAndGet_...` | `G.MarkSeen_...` (non-numeric), SEEN `MarkSeen_DeletedTask_IsNotFound` |
| RemovePhoto | `G.RemovePhoto_Stranger_IsPermissionDenied_AndThePhotoStays` | `G.RemovePhoto_Creator_RemovesThePhotoRow` | `G.RemovePhoto_UnknownPhoto_IsNotFound_NonNumericIsInvalidArgument` |
| GetCreatePolicy | `G.GetCreatePolicy_Outsider_IsPermissionDenied` | `G.GetCreatePolicy_LeaderAndEmployee_...`, `G.GetCreatePolicy_WithTheRuleOn_LocksAnEmployee` | `G.GetCreatePolicy_NonNumericPropertyId_IsInvalidArgument` |
| ListGroups | `G.ListGroups_Outsider_IsPermissionDenied` | `G.ListGroups_Leader_AnswersTheGroupsOfTheProperty` | `G.ListGroups_NonNumericPropertyId_IsInvalidArgument` |

## gRPC: Settings

| RPC | Permission refused | Happy path | Validation |
|---|---|---|---|
| RegisterPushToken | PT `RegisterPushToken_NoResolvableWorker_ThrowsUnauthenticated` | PT `RegisterPushToken_NewToken_CreatesRow` | PT `RegisterPushToken_EmptyToken_...`, `_MissingAppId_...`, `_MissingInstallationId_...` |
| ReportInstall | PT `ReportInstall_NoResolvableWorker_ThrowsUnauthenticated` | PT `ReportInstall_NewInstall_...` | PT `ReportInstall_MissingIdentity_ThrowsInvalidArgument` |
| GetUserPrefs | SP `SetUserPrefs_UnknownCaller_IsUnauthenticated` (covers Get too) | SP `GetUserPrefs_NoRow_ReturnsTheDefaults` | SP `GetUserPrefs_EmptyAppId_IsInvalidArgument` |
| SetUserPrefs | SP `SetUserPrefs_UnknownCaller_IsUnauthenticated` | SP `SetUserPrefs_ReplacesAppPrefs` | SP `SetUserPrefs_InvalidMinutes_IsInvalidQuietHours`, `_EmptyAppId_IsInvalidArgument` |

## Findings (reported, not changed)

1. A task can be created with an empty title through REST `POST adhoc` and gRPC `CreateTask` (`success=true`); nothing validates the title.
2. REST answers a permission refusal on almost every route as HTTP 200 with `success=false`, not 403 (only `kpis`, `admin/*`, `GET photos/{id}` and the access filter use a status code).
3. gRPC `ListTasks` ignores an unparseable `property_id` (no filter) where every other RPC answers INVALID_ARGUMENT for a non-numeric id.
