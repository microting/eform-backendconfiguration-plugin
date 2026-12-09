import {describe, expect, it} from 'vitest';
import {da} from '../../i18n/da';
import {enUS} from '../../i18n/enUS';

/** WS-N (Adhoc M6 web list and folder tree): every new text exists in English and Danish. */
const NEW_KEYS = [
  'To distribute',
  'Open tasks',
  'Finished tasks',
  'New',
  'In progress',
  'Finished',
  'Archived task',
  'Not set',
  'Yesterday',
  'Search task',
  'All assignees',
  'No folder',
  'Expand',
  'Collapse',
  'Expand all',
  'Collapse all',
  'New folder in {{path}}',
  'New top-level folder',
  'Save name',
  'Show the folder',
  'No tasks in the folder.',
  'Drag them into a folder, or',
  'Select {{title}}',
  'The folder must have a name.',
  'The folder cannot be moved into itself.',
  'A folder cannot be moved into its own subfolder.',
  'There can be at most three levels of folders. "{{name}}" has subfolders of its own and cannot be placed that deep.',
  'Drag to All tasks to make the folder top level.',
  'adhocFolderTreeHelp',
  'Delete the folder "{{name}}"?',
  '{{folders}} folders and {{tasks}} tasks are affected. The tasks are moved to "No folder".',
  'Move folder',
  'Before {{name}}',
  'Inside {{name}}',
];

/** Texts the new templates and code reuse; they must stay. */
const REUSED_KEYS = [
  'All tasks', 'Folder', 'Folders', 'Folder name', 'Rename folder', 'Delete folder', 'Move to folder', 'All properties',
  'Assigned to', 'Deadline', 'Top level', 'Move', 'New task', 'Status', 'Task', 'Tasks', 'Property', 'Everyone', 'Urgent', 'Overdue', 'Today',
  'Archived', 'Tags', 'Create', 'Cancel', 'Delete', 'Select all', 'Clear selection', '{{count}} selected',
  '{{count}} tasks',
];

/** The list's and the tree's templates, relative to the plugin module folder (read from disk: specs run under Node). */
const TEMPLATE_DIRS = [
  'modules/adhoc/components/adhoc-container',
  'modules/adhoc/components/adhoc-filters',
  'modules/adhoc/components/adhoc-table',
  'modules/adhoc/components/adhoc-folder-delete-modal',
  'components/adhoc-folder-tree',
  'modules/adhoc/components/adhoc-task-panel',
  'modules/adhoc/components/adhoc-deadline-picker',
  'modules/adhoc/components/adhoc-assignee-box',
  'modules/adhoc/components/adhoc-panel-comments',
];

/** WS-O (side panel, Udsend, create mode): new keys, incl. those only the TypeScript passes to translate. */
const WS_O_KEYS = [
  'AdhocEventRemovedSuffix',
  'AdhocEventWithComment',
  'AdhocToastDispatched',
  'AdhocToastDispatchedNoDeadline',
  'AdhocToastRedispatched',
  '"{{title}}" is in To distribute.',
  'Task panel',
  'More actions',
  'Task text',
  'Tomorrow',
  '1 week',
  'Remove deadline',
  'New tag',
  'Add picture',
  'Remove picture',
  'Changes are not saved',
  'You have not sent out the changes',
  'Discard changes?',
  'Discard',
  'Save or undo the changes first.',
  'No one assigned',
  'Remove {{name}}',
  'Groups',
  'Search employee',
  'New: {{names}}.',
  'Removed: {{names}}.',
  'Send out task',
  'Send out task again',
  'Choose recipients under Assigned to and a deadline under Deadline.',
  'Write a comment…',
  'Send comment',
  'Mark as done',
  'Restore',
  'Delete the task? It cannot be restored. Comments and pictures are deleted too.',
  'Create task',
  'Create and send out',
  'Without recipients the task lands in To distribute.',
  'AdhocEditConflictKept',
  'Your comment is not sent',
  'AdhocEventDeadlineCleared',
  'The task was created, but a picture could not be uploaded.',
];

async function readTemplates(): Promise<Record<string, string>> {
  // @ts-ignore - Node built-ins: the unit-test builder runs specs in Node, but the app tsconfig has no Node types.
  const fs = await import('node:fs');
  // @ts-ignore
  const path = await import('node:path');
  // @ts-ignore
  const root = path.join(process.cwd(), 'src/app/plugins/modules/backend-configuration-pn');
  const result: Record<string, string> = {};
  for (const dir of TEMPLATE_DIRS) {
    for (const name of fs.readdirSync(path.join(root, dir)).filter((n: string) => n.endsWith('.html'))) {
      result[`${dir}/${name}`] = fs.readFileSync(path.join(root, dir, name), 'utf8');
    }
  }
  return result;
}

describe('Adhoc M6 list texts (da + en)', () => {
  it('every new key has an English and a Danish text', () => {
    for (const key of [...NEW_KEYS, ...REUSED_KEYS, ...WS_O_KEYS]) {
      expect(enUS[key], `enUS['${key}']`).toBeTruthy();
      expect(da[key], `da['${key}']`).toBeTruthy();
    }
  });

  it('the Danish texts are the mockup wording', () => {
    expect(da['To distribute']).toBe('Til fordeling');
    expect(da['No folder']).toBe('Uden mappe');
    expect(da['A folder cannot be moved into its own subfolder.'])
      .toBe('En mappe kan ikke flyttes ind i sin egen undermappe.');
  });

  it('WS-O: the panel texts are the mockup wording', () => {
    expect(da['Send out task']).toBe('Udsend opgave');
    expect(da['Send out task again']).toBe('Udsend opgave igen');
    expect(da['AdhocEventRedispatched']).toBe('Udsendt igen af {{name}} kl. {{time}} til {{list}}');
    expect(da['AdhocEventSeen']).toBe('Set af {{name}} kl. {{time}}');
    expect(da['AdhocEventRemovedSuffix']).toBe(' (fjernet: {{removed}})');
    expect(da['Discard changes?']).toBe('Kassér ændringer?');
    expect(da['Delete the task? It cannot be restored. Comments and pictures are deleted too.'])
      .toBe('Slet opgaven? Den kan ikke gendannes. Kommentarer og billeder slettes også.');
  });

  it('no template of the list or the tree uses a key missing from enUS', async () => {
    const files = Object.entries(await readTemplates());
    expect(files.length).toBe(9);
    const missing: string[] = [];
    for (const [file, html] of files) {
      for (const match of html.matchAll(/'((?:[^'\\]|\\.)+)'\s*\|\s*translate/g)) {
        if (!enUS[match[1]]) {
          missing.push(`${file}: ${match[1]}`);
        }
      }
    }
    expect(missing).toEqual([]);
  });
});
