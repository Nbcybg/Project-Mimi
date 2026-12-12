import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';

/** Credentials of one AWS profile, as the Bedrock SDK's `credentialProvider` returns them. */
export interface BedrockCredentials {
  accessKeyId: string;
  secretAccessKey: string;
  sessionToken?: string;
}

/** One `key = value` section of an AWS shared credentials/config file. */
function iniSections(text: string): Map<string, Map<string, string>> {
  const sections = new Map<string, Map<string, string>>();
  let current: Map<string, string> | undefined;
  for (const rawLine of text.split(/\r?\n/)) {
    const line = rawLine.trim();
    if (!line || line.startsWith('#') || line.startsWith(';')) continue;
    const section = /^\[(.+)]$/.exec(line);
    if (section) {
      // The config file names profiles `[profile <name>]`, the credentials file just `[<name>]`.
      const name = section[1]!.replace(/^profile\s+/, '');
      current = sections.get(name) ?? new Map();
      sections.set(name, current);
      continue;
    }
    const pair = /^([^=]+)=(.*)$/.exec(line);
    if (pair && current) current.set(pair[1]!.trim().toLowerCase(), pair[2]!.trim());
  }
  return sections;
}

/**
 * Reads one profile's static credentials from the shared AWS files
 * (`AWS_SHARED_CREDENTIALS_FILE` or `~/.aws/credentials`, then
 * `AWS_CONFIG_FILE` or `~/.aws/config`). The Bedrock SDK itself only reads the
 * environment, so a named profile has to be resolved here and handed over as a
 * `credentialProvider`. Static keys only: an SSO / credential_process / role_arn
 * profile throws a message saying so. Throws when the profile or its keys are not there.
 */
export function bedrockProfileCredentials(profile: string, env: NodeJS.ProcessEnv = process.env): BedrockCredentials {
  const name = profile.trim();
  if (!name) throw new Error('An AWS profile name is required for Amazon Bedrock.');
  const files = [
    env.AWS_SHARED_CREDENTIALS_FILE || path.join(os.homedir(), '.aws', 'credentials'),
    env.AWS_CONFIG_FILE || path.join(os.homedir(), '.aws', 'config'),
  ];
  let foundSection = false;
  for (const file of files) {
    let text: string;
    try {
      text = fs.readFileSync(file, 'utf8');
    } catch {
      continue;
    }
    const section = iniSections(text).get(name);
    if (section) foundSection = true;
    const accessKeyId = section?.get('aws_access_key_id');
    const secretAccessKey = section?.get('aws_secret_access_key');
    if (accessKeyId && secretAccessKey) {
      const sessionToken = section?.get('aws_session_token');
      return { accessKeyId, secretAccessKey, ...(sessionToken ? { sessionToken } : {}) };
    }
  }
  if (foundSection) {
    // The profile exists but carries no static keys: SSO, credential_process and
    // role_arn profiles need a credential process / token exchange this reader does
    // not run. Say so plainly instead of claiming the profile has no credentials.
    throw new Error(
      `AWS profile "${name}" exists in ${files.join(' or ')} but has no static aws_access_key_id/aws_secret_access_key to read. ` +
        'A named profile in Mimi supports static credentials only — SSO, credential_process and role-assumption profiles are not read from a profile here. ' +
        'Add static keys to the profile, or leave the profile empty so the AWS SDK default credential chain (environment / default profile) is used instead.',
    );
  }
  throw new Error(
    `AWS profile "${name}" has no credentials in ${files.join(' or ')}. ` +
      'Create the profile there (aws configure --profile …), set AWS_PROFILE, or leave the profile empty to use the environment / default chain.',
  );
}
