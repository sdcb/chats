import {
  ErrorContent,
  FileContent,
  FileDef,
  MessageContentType,
  ReasoningContent,
  ResponseContent,
  TempFileContent,
  TextContent,
  ToolCallContent,
  ToolResponseContent,
} from '@/types/chat';
import { IStep } from '@/types/chatMessage';

export interface AssistantTextEntry {
  content: TextContent;
  step: IStep;
  isLastInStep: boolean;
}

export interface AssistantErrorEntry {
  content: ErrorContent;
  step: IStep;
}

export interface AssistantFileEntry {
  content: FileContent | TempFileContent;
  file: FileDef;
}

export interface AssistantDeliveredFileEntry extends AssistantFileEntry {
  deliveryToolCallId: string;
}

export interface ToolActivityThinkingItem {
  kind: 'thinking';
  key: string;
  content: ReasoningContent;
  step: IStep;
}

export interface ToolActivityToolItem {
  kind: 'tool';
  key: string;
  toolCall: ToolCallContent;
  toolResponse?: ToolResponseContent;
  artifacts: FileDef[];
  step: IStep;
  failed: boolean;
  finished: boolean;
}

export type ToolActivityTimelineItem =
  | ToolActivityThinkingItem
  | ToolActivityToolItem;

export interface ToolActivitySegment {
  key: string;
  timeline: ToolActivityTimelineItem[];
  thinkingCount: number;
  toolCallCount: number;
  failedToolCount: number;
}

export type AssistantDisplayBlock =
  | {
      kind: 'text';
      key: string;
      entry: AssistantTextEntry;
    }
  | {
      kind: 'work';
      key: string;
      segment: ToolActivitySegment;
    };

export interface ToolActivityPresentation {
  blocks: AssistantDisplayBlock[];
  files: AssistantFileEntry[];
  deliveredFiles: AssistantDeliveredFileEntry[];
  errors: AssistantErrorEntry[];
  hasWork: boolean;
  thinkingCount: number;
  toolCallCount: number;
  failedToolCount: number;
}

const isFileContent = (
  content: ResponseContent,
): content is FileContent | TempFileContent =>
  content.$type === MessageContentType.fileId ||
  content.$type === MessageContentType.tempFileId;

const getFileDef = (content: FileContent | TempFileContent): FileDef | null => {
  return typeof content.c === 'string' ? null : content.c;
};

const isToolCallResponseComplete = (
  toolCall: ToolCallContent,
  toolResponse?: ToolResponseContent,
): boolean => {
  if (toolCall.completed === true) {
    return true;
  }
  return !!toolResponse && toolResponse.progress === undefined;
};

interface ToolFileTarget {
  sessionId?: string;
  path?: string;
  fileName?: string;
}

const normalizeToolFilePath = (path: string): string => {
  const normalized = path.trim().replace(/\\/g, '/').replace(/\/+/g, '/');
  const rooted = normalized.startsWith('/') ? normalized : `/app/${normalized}`;
  return rooted.length > 1 && rooted.endsWith('/')
    ? rooted.slice(0, -1)
    : rooted;
};

const getPathBaseName = (path: string): string => {
  const lastSlash = path.lastIndexOf('/');
  return lastSlash >= 0 ? path.slice(lastSlash + 1) : path;
};

const getFileTargetKey = (
  sessionId: string | undefined,
  path: string | undefined,
): string | undefined => (path ? `${sessionId ?? ''}|${path}` : undefined);

const getToolFileTarget = (toolCall: ToolCallContent): ToolFileTarget => {
  const args = parseToolArgs(toolCall.p);
  const rawPath = getStringArg(args, 'path');
  return {
    sessionId: getStringArg(args, 'sessionId'),
    path: rawPath ? normalizeToolFilePath(rawPath) : undefined,
    fileName: getStringArg(args, 'fileName'),
  };
};

export const buildToolActivity = (steps: IStep[]): ToolActivityPresentation => {
  const toolCallsById = new Map<string, ToolCallContent>();
  const toolResponsesById = new Map<string, ToolResponseContent>();
  let lastToolStepIndex = -1;

  steps.forEach((step, stepIndex) => {
    step.contents.forEach((content) => {
      if (content.$type === MessageContentType.toolCall) {
        toolCallsById.set(content.u, content);
        lastToolStepIndex = Math.max(lastToolStepIndex, stepIndex);
      } else if (content.$type === MessageContentType.toolResponse) {
        toolResponsesById.set(content.u, content);
        lastToolStepIndex = Math.max(lastToolStepIndex, stepIndex);
      }
    });
  });

  const filesByToolCallId = new Map<string, AssistantFileEntry[]>();
  const viewImageFileEntries: Array<{
    call: ToolCallContent;
    entry: AssistantFileEntry;
  }> = [];
  const deliverFileArtifactsByCallId = new Map<
    string,
    AssistantFileEntry[]
  >();
  const files: AssistantFileEntry[] = [];
  let lastSeenToolCallId: string | undefined;

  steps.forEach((step) => {
    let lastResponseId: string | undefined;
    const stepOnlyContainsFiles = step.contents.every((content) =>
      isFileContent(content),
    );

    step.contents.forEach((content) => {
      if (content.$type === MessageContentType.toolCall) {
        lastSeenToolCallId = content.u;
        return;
      }

      if (content.$type === MessageContentType.toolResponse) {
        lastResponseId = content.u;
        return;
      }

      if (!isFileContent(content)) {
        return;
      }

      const file = getFileDef(content);
      if (!file) {
        return;
      }

      const ownerId =
        lastResponseId ?? (stepOnlyContainsFiles ? lastSeenToolCallId : undefined);
      const ownerCall = ownerId ? toolCallsById.get(ownerId) : undefined;
      const ownerName = ownerCall?.n;

      if (ownerId && ownerCall && ownerName === 'view_image') {
        const entry: AssistantFileEntry = { content, file };
        const artifacts = filesByToolCallId.get(ownerId) ?? [];
        artifacts.push(entry);
        filesByToolCallId.set(ownerId, artifacts);
        viewImageFileEntries.push({ call: ownerCall, entry });
        return;
      }

      if (ownerId && ownerName === 'deliver_file') {
        const artifacts = deliverFileArtifactsByCallId.get(ownerId) ?? [];
        artifacts.push({ content, file });
        deliverFileArtifactsByCallId.set(ownerId, artifacts);
        return;
      }

      // Legacy/unknown attachments stay visible outside the work log.
      files.push({ content, file });
    });
  });

  const viewImageByPathKey = new Map<string, AssistantFileEntry>();
  const viewImageByBaseKey = new Map<string, AssistantFileEntry[]>();
  viewImageFileEntries.forEach(({ call, entry }) => {
    const target = getToolFileTarget(call);
    const pathKey = getFileTargetKey(target.sessionId, target.path);
    if (pathKey && !viewImageByPathKey.has(pathKey)) {
      viewImageByPathKey.set(pathKey, entry);
    }
    if (target.path) {
      const baseKey = getFileTargetKey(
        target.sessionId,
        getPathBaseName(target.path),
      );
      if (baseKey) {
        const matches = viewImageByBaseKey.get(baseKey) ?? [];
        matches.push(entry);
        viewImageByBaseKey.set(baseKey, matches);
      }
    }
  });

  const deliveredFiles: AssistantDeliveredFileEntry[] = [];
  const deliveredFileIds = new Set<string>();
  const deliveredSourceKeys = new Set<string>();
  const withDisplayFileName = (
    entry: AssistantFileEntry,
    fileName: string | undefined,
  ): AssistantFileEntry => {
    if (!fileName || entry.file.fileName === fileName) {
      return entry;
    }
    return { ...entry, file: { ...entry.file, fileName } };
  };

  steps.forEach((step) => {
    step.contents.forEach((content) => {
      if (
        content.$type !== MessageContentType.toolCall ||
        content.n !== 'deliver_file'
      ) {
        return;
      }

      const response = toolResponsesById.get(content.u);
      if (!response || response.isSuccess === false) {
        return;
      }

      const target = getToolFileTarget(content);
      const sourceKey = getFileTargetKey(target.sessionId, target.path);
      const directArtifacts = deliverFileArtifactsByCallId.get(content.u) ?? [];
      if (directArtifacts.length > 0) {
        directArtifacts.forEach((artifact) => {
          const entry = withDisplayFileName(artifact, target.fileName);
          if (!deliveredFileIds.has(entry.file.id)) {
            deliveredFileIds.add(entry.file.id);
            deliveredFiles.push({
              ...entry,
              deliveryToolCallId: content.u,
            });
          }
          if (sourceKey) {
            deliveredSourceKeys.add(sourceKey);
          }
        });
        return;
      }

      if (sourceKey && deliveredSourceKeys.has(sourceKey)) {
        return;
      }

      // Compatibility for historical messages: older backend deduplicated
      // deliver_file against an earlier view_image attachment and produced no
      // deliver_file-owned file entry. Promote the matching view_image artifact
      // into the visible delivered-files section.
      let matched = sourceKey ? viewImageByPathKey.get(sourceKey) : undefined;
      if (!matched && target.path) {
        const baseKey = getFileTargetKey(
          target.sessionId,
          getPathBaseName(target.path),
        );
        const matches = baseKey ? viewImageByBaseKey.get(baseKey) : undefined;
        if (matches && matches.length > 0) {
          matched = matches[matches.length - 1];
        }
      }
      if (!matched) {
        return;
      }

      const entry = withDisplayFileName(matched, target.fileName);
      deliveredFiles.push({ ...entry, deliveryToolCallId: content.u });
      if (sourceKey) {
        deliveredSourceKeys.add(sourceKey);
      }
    });
  });

  const blocks: AssistantDisplayBlock[] = [];
  const errors: AssistantErrorEntry[] = [];
  let currentWork: ToolActivitySegment | null = null;
  let nextWorkKeyId = 0;
  let thinkingCount = 0;
  let toolCallCount = 0;
  let failedToolCount = 0;

  const createWork = (): ToolActivitySegment => ({
    key: `work-${nextWorkKeyId++}`,
    timeline: [],
    thinkingCount: 0,
    toolCallCount: 0,
    failedToolCount: 0,
  });

  const addWorkItem = (
    segment: ToolActivitySegment,
    item: ToolActivityTimelineItem,
  ) => {
    segment.timeline.push(item);
    if (item.kind === 'thinking') {
      segment.thinkingCount += 1;
      thinkingCount += 1;
    } else {
      segment.toolCallCount += 1;
      toolCallCount += 1;
      if (item.failed) {
        segment.failedToolCount += 1;
        failedToolCount += 1;
      }
    }
  };

  const appendWorkItem = (item: ToolActivityTimelineItem) => {
    if (!currentWork) {
      currentWork = createWork();
    }
    addWorkItem(currentWork, item);
  };

  const flushWork = () => {
    if (currentWork && currentWork.timeline.length > 0) {
      blocks.push({
        kind: 'work',
        key: currentWork.key,
        segment: currentWork,
      });
    }
    currentWork = null;
  };

  steps.forEach((step, stepIndex) => {
    step.contents.forEach((content, contentIndex) => {
      if (content.$type === MessageContentType.error) {
        errors.push({ content, step });
        return;
      }

      if (content.$type === MessageContentType.reasoning) {
        if (content.c.trim() || content.finished === false) {
          appendWorkItem({
            kind: 'thinking',
            key: `thinking-${step.id || stepIndex}-${content.i || contentIndex}`,
            content,
            step,
          });
        }
        return;
      }

      if (content.$type === MessageContentType.toolCall) {
        const toolResponse = toolResponsesById.get(content.u);
        const failed = toolResponse?.isSuccess === false;
        appendWorkItem({
          kind: 'tool',
          key: `tool-${step.id || stepIndex}-${content.u || content.i || contentIndex}`,
          toolCall: content,
          toolResponse,
          artifacts: (filesByToolCallId.get(content.u) ?? []).map(
            (entry) => entry.file,
          ),
          step,
          failed,
          finished: isToolCallResponseComplete(content, toolResponse),
        });
        return;
      }

      if (content.$type !== MessageContentType.text) {
        return;
      }

      const isFinalStep = stepIndex > lastToolStepIndex;
      const carriedThinking: ToolActivityThinkingItem[] = [];

      // 同一 step 里模型可能在一次 Responses 输出中产生多段文本与工具调用。
      // 非最终文本前的尾部思考代表即将开始的下一段工作：把它移到这条自言自语之后，
      // 避免摘要被拆成「思考 → 自言自语 → 工具」或所有自言自语被集中到顶部。
      if (currentWork && !isFinalStep) {
        while (currentWork.timeline.length > 0) {
          const lastItem =
            currentWork.timeline[currentWork.timeline.length - 1];
          if (lastItem.kind !== 'thinking') {
            break;
          }
          currentWork.timeline.pop();
          currentWork.thinkingCount -= 1;
          thinkingCount -= 1;
          carriedThinking.unshift(lastItem);
        }
      }

      flushWork();
      blocks.push({
        kind: 'text',
        key: `text-${stepIndex}-${contentIndex}-${content.i || 'stream'}`,
        entry: {
          content,
          step,
          isLastInStep: contentIndex === step.contents.length - 1,
        },
      });

      if (carriedThinking.length > 0) {
        currentWork = createWork();
        carriedThinking.forEach((item) => addWorkItem(currentWork!, item));
      }
    });
  });

  flushWork();

  return {
    blocks,
    files,
    deliveredFiles,
    errors,
    hasWork: blocks.some((block) => block.kind === 'work'),
    thinkingCount,
    toolCallCount,
    failedToolCount,
  };
};

export const truncateToolText = (text: string, maxLength = 96): string => {
  const singleLine = text.replace(/\s+/g, ' ').trim();
  if (singleLine.length <= maxLength) {
    return singleLine;
  }
  return `${singleLine.slice(0, Math.max(0, maxLength - 1))}…`;
};

const parseToolArgs = (parameters: string): Record<string, unknown> | null => {
  try {
    const parsed = JSON.parse(parameters || '{}');
    return parsed && typeof parsed === 'object' && !Array.isArray(parsed)
      ? (parsed as Record<string, unknown>)
      : null;
  } catch {
    return null;
  }
};

const getStringArg = (args: Record<string, unknown> | null, key: string): string | undefined => {
  const value = args?.[key];
  return typeof value === 'string' && value.trim() ? value.trim() : undefined;
};

export const getToolActivitySummary = (toolCall: ToolCallContent): string => {
  const baseName = toolCall.d || toolCall.n || 'tool';
  const args = parseToolArgs(toolCall.p);
  let detail: string | undefined;

  switch (toolCall.n) {
    case 'run_command':
      detail = getStringArg(args, 'command');
      break;
    case 'write_file':
    case 'view_image':
      detail = getStringArg(args, 'path');
      break;
    case 'deliver_file':
      detail = getStringArg(args, 'fileName') || getStringArg(args, 'path');
      break;
    case 'destroy_session':
      detail = getStringArg(args, 'sessionId');
      break;
    case 'create_docker_session':
      detail = getStringArg(args, 'label') || getStringArg(args, 'image');
      break;
    case 'download_chat_files': {
      const patterns = args?.patterns;
      if (Array.isArray(patterns)) {
        detail = patterns
          .filter((item): item is string => typeof item === 'string')
          .join(', ');
      }
      break;
    }
    default:
      detail = getStringArg(args, 'path') || getStringArg(args, 'query');
      break;
  }

  return truncateToolText(detail ? `${baseName}: ${detail}` : baseName);
};
