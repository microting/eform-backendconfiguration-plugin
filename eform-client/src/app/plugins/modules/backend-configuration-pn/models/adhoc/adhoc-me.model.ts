import {AdhocActorKind} from './adhoc-task.model';

/** GET adhoc/me (spec §17.1): who the signed-in user is to Adhoc. */
export interface AdhocMeModel {
  actorKind: AdhocActorKind;
  siteId: number | null;
  userId: number | null;
  name: string;
  role: 'owner' | 'leader' | 'adhoc' | 'employee' | 'none';
  propertyIds: number[];
  /** IANA tenant zone (spec §8, H8): Historik renders event times in it. */
  timeZone?: string;
  /** AdhocLiveSyncEnabled: true = join the adhoc live hub; false/missing = poll. */
  liveSync?: boolean;
}
