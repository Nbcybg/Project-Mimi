import { z } from 'zod';
import { defineTool, type ToolDefinition } from '../tools/registry.ts';
import type { CodeSessionStore } from './code-session-store.ts';
import { MAX_PLAN_BYTES, MAX_PLAN_TITLE, type PlanFiles } from './plan-files.ts';
import { folderName } from './work-folders.ts';

/**
 * `plan_write`: saves the plan of a Code session as a markdown file for people and other agents to read.
 * The model gives a title and the text, never a path: the file's name and folder are made by the core.
 */
export function createPlanWriteTool(files: PlanFiles, sessions: CodeSessionStore): ToolDefinition<any> {
  return defineTool({
    name: 'plan_write',
    description:
      'Save the plan of this coding session as a markdown file the user (or another agent) can read later. ' +
      'Write it so someone who has not seen this conversation can carry it out: the goal, what you found, the steps in order, the files involved, and how to check the result. ' +
      'Send the whole text every time; calling it again with the same title the same day replaces your earlier version. You choose no file name or folder. ' +
      'It works only inside a Code session, and it is the only thing a plan-mode session may write.',
    risk: 'write',
    target: 'core',
    inputSchema: z.object({
      title: z.string().min(1).max(MAX_PLAN_TITLE).describe('A short title of the plan; it becomes part of the file name'),
      markdown: z.string().min(1).max(MAX_PLAN_BYTES).describe('The plan, in markdown'),
    }),
    summarize: (input) => `Save the plan "${input.title.slice(0, 80)}"`,
    async execute(input, context) {
      const session = sessions.byThread(context.thread);
      if (!session) throw new Error('plan_write works only inside a Code session.');
      const saved = files.write({ thread: session.thread, project: folderName(session.folder), title: input.title, markdown: input.markdown });
      return `${saved.created ? 'Saved' : 'Updated'} the plan as ${saved.file} in ${files.folder}.`;
    },
  });
}
