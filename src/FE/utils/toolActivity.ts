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

  const filesByToolCallId = new Map<string, FileDef[]>();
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
      const ownerName = ownerId ? toolCallsById.get(ownerId)?.n : undefined;

      if (ownerId && ownerName === 'view_image') {
        const artifacts = filesByToolCallId.get(ownerId) ?? [];
        artifacts.push(file);
        filesByToolCallId.set(ownerId, artifacts);
        return;
      }

      // deliver_file artifacts and legacy/unknown attachments stay visible outside the work log.
      files.push({ content, file });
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
          artifacts: filesByToolCallId.get(content.u) ?? [],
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
    case 'deliver_file':
      detail = getStringArg(args, 'path');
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
