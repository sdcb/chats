import { ReactNode, useEffect, useMemo, useState } from 'react';

import useTranslation from '@/hooks/useTranslation';

import { isChatting } from '@/utils/chats';
import {
  getToolActivitySummary,
  ToolActivityPresentation,
} from '@/utils/toolActivity';

import { ChatSpanStatus, ChatStatus, FileDef } from '@/types/chat';

import { loadComponentOnce } from '@/components/common/loadComponentOnce';
import FilePreview from '@/components/FilePreview/FilePreview';
import { MarkdownLoadingFallback } from '@/components/Markdown/markdownShared';
import { IconCheck, IconChevronRight, IconCircleX } from '@/components/Icons';
import StepInfoBubble from './StepInfoBubble';

import { cn } from '@/lib/utils';

const ToolCallBlock = loadComponentOnce<{
  toolCall: import('@/types/chat').ToolCallContent;
  toolResponse?: import('@/types/chat').ToolResponseContent;
  chatStatus?: ChatSpanStatus;
}>({
  cacheKey: 'Markdown/ToolCallBlock',
  loader: () =>
    import('@/components/Markdown/ToolCallBlock').then((mod) => mod.default),
  renderFallback: () => (
    <div className="h-8 w-40 animate-pulse rounded-md bg-muted" />
  ),
});

const ThinkingMessage = loadComponentOnce<{
  readonly?: boolean;
  content: string;
  finished?: boolean;
  messageId: string;
  stepId?: string;
  chatId?: string;
  chatShareId?: string;
  chatStatus: ChatStatus;
}>({
  cacheKey: 'ChatMessage/ThinkingMessage',
  loader: () => import('./ThinkingMessage').then((mod) => mod.default),
  renderFallback: () => <MarkdownLoadingFallback />,
});

interface Props {
  activity: ToolActivityPresentation;
  messageId: string;
  messageStatus: ChatSpanStatus;
  chatStatus: ChatStatus;
  showPerStepActions: boolean;
  chatId?: string;
  chatShareId?: string;
  imageGallery: string[];
  onImageClick: (
    imageUrl: string,
    allImages: string[],
    event: React.MouseEvent<HTMLImageElement>,
  ) => void;
  forceExpanded?: boolean;
}

const ToolActivityGroup = ({
  activity,
  messageId,
  messageStatus,
  chatStatus,
  showPerStepActions,
  chatId,
  chatShareId,
  imageGallery,
  onImageClick,
  forceExpanded = false,
}: Props) => {
  const { t } = useTranslation();
  const [isOpen, setIsOpen] = useState(false);
  const [isManuallyToggled, setIsManuallyToggled] = useState(false);
  const isRunning = isChatting(messageStatus);
  const hasFailure =
    activity.failedToolCount > 0 || messageStatus === ChatSpanStatus.Failed;

  // 失败时自动展开，除非用户已经手动操作过。
  useEffect(() => {
    if (isManuallyToggled) {
      return;
    }
    if (!isRunning && hasFailure) {
      setIsOpen(true);
    }
  }, [hasFailure, isManuallyToggled, isRunning]);

  const activeToolItem = useMemo(() => {
    for (let i = activity.timeline.length - 1; i >= 0; i -= 1) {
      const item = activity.timeline[i];
      if (item.kind === 'tool' && !item.finished) {
        return item;
      }
    }
    return undefined;
  }, [activity.timeline]);

  const lastTimelineItem = activity.timeline[activity.timeline.length - 1];
  const isThinking =
    !activeToolItem &&
    lastTimelineItem?.kind === 'thinking' &&
    lastTimelineItem.content.finished === false;

  const toggleOpen = () => {
    setIsOpen((current) => !current);
    setIsManuallyToggled(true);
  };

  const summaryParts: ReactNode[] = [];
  if (activity.thinkingCount > 0) {
    summaryParts.push(
      <span key="thinking">
        {t(activity.thinkingCount === 1 ? '1 thought' : '{{count}} thoughts', {
          count: activity.thinkingCount,
        })}
      </span>,
    );
  }
  if (activity.toolCallCount > 0) {
    summaryParts.push(
      <span key="tools">
        {t(activity.toolCallCount === 1 ? '1 tool call' : '{{count}} tool calls', {
          count: activity.toolCallCount,
        })}
      </span>,
    );
  }
  if (activity.failedToolCount > 0) {
    summaryParts.push(
      <span key="failed" className="text-destructive">
        {t(activity.failedToolCount === 1 ? '1 failed' : '{{count}} failed', {
          count: activity.failedToolCount,
        })}
      </span>,
    );
  }

  const joinedSummaryParts: ReactNode[] = [];
  summaryParts.forEach((part, index) => {
    if (index > 0) {
      joinedSummaryParts.push(
        <span key={`sep-${index}`} className="text-muted-foreground/60">
          ·
        </span>,
      );
    }
    joinedSummaryParts.push(part);
  });

  const runningLabel = activeToolItem
    ? t('Running: {{action}}', {
        action: getToolActivitySummary(activeToolItem.toolCall),
      })
    : isThinking
      ? t('Thinking...')
      : t('Working...');

  const expanded = forceExpanded || isOpen;
  const statusIcon = isRunning ? (
    <span
      className="inline-block h-3.5 w-3.5 shrink-0 rounded-full border-2 border-muted-foreground/30 border-t-primary motion-safe:animate-spin motion-reduce:animate-pulse"
      aria-hidden="true"
    />
  ) : hasFailure ? (
    <IconCircleX
      size={15}
      stroke="currentColor"
      className="shrink-0 text-destructive"
    />
  ) : (
    <IconCheck
      size={15}
      stroke="currentColor"
      className="shrink-0 text-emerald-600 dark:text-emerald-400"
    />
  );

  return (
    <div
      className="my-1"
      data-testid="tool-activity-group"
      data-running={isRunning ? 'true' : 'false'}
      data-tool-count={activity.toolCallCount}
      data-thinking-count={activity.thinkingCount}
      data-failed-count={activity.failedToolCount}
    >
      <button
        type="button"
        aria-expanded={expanded}
        aria-label={
          expanded
            ? t('Collapse execution details')
            : t('Expand execution details')
        }
        data-testid="tool-activity-toggle"
        onClick={forceExpanded ? undefined : toggleOpen}
        className={cn(
          'group inline-flex max-w-full items-center gap-1.5 rounded-md px-2.5 py-1 text-xs leading-none transition-colors',
          'text-muted-foreground hover:bg-muted/70 hover:text-foreground',
          isRunning && 'bg-primary/5 text-foreground',
        )}
      >
        {statusIcon}
        <span className="flex min-w-0 items-center gap-1.5 overflow-hidden">
          <span className="flex shrink-0 items-center gap-1.5 font-medium">
            {joinedSummaryParts}
          </span>
          {isRunning && (
            <>
              <span className="shrink-0 text-muted-foreground/60">·</span>
              <span className="min-w-0 truncate font-normal text-muted-foreground">
                {runningLabel}
              </span>
            </>
          )}
        </span>
        {!forceExpanded && (
          <span
            className={cn(
              'ml-0.5 flex shrink-0 items-center transition-transform duration-200',
              expanded && 'rotate-90',
            )}
          >
            <IconChevronRight size={16} className="stroke-muted-foreground" />
          </span>
        )}
      </button>

      {expanded && (
        <div
          className="mt-1.5 ml-2 space-y-1 border-l border-border/70 pb-1 pl-3"
          data-testid="tool-activity-timeline"
        >
          {activity.timeline.map((item) => {
            if (item.kind === 'thinking') {
              return (
                <ThinkingMessage
                  key={item.key}
                  content={item.content.c}
                  finished={item.content.finished}
                  messageId={messageId}
                  stepId={item.step.id}
                  chatId={chatId}
                  chatShareId={chatShareId}
                  chatStatus={chatStatus}
                />
              );
            }

            const showStepInfo =
              showPerStepActions &&
              !!item.step.id &&
              !item.step.edited;

            return (
              <div
                key={item.key}
                className="relative group/item"
                data-testid="tool-activity-item"
                data-tool-name={item.toolCall.n}
                data-tool-failed={item.failed ? 'true' : 'false'}
              >
                <ToolCallBlock
                  toolCall={item.toolCall}
                  toolResponse={item.toolResponse}
                  chatStatus={messageStatus}
                />
                {item.artifacts.length > 0 && (
                  <div className="mt-1.5 flex flex-wrap gap-2">
                    {item.artifacts.map((file: FileDef, index: number) => (
                      <FilePreview
                        key={`artifact-${item.key}-${file.id || index}`}
                        file={file}
                        maxHeight={180}
                        onImageClick={onImageClick}
                        imageGallery={imageGallery}
                      />
                    ))}
                  </div>
                )}
                {showStepInfo && (
                  <div
                    className={cn(
                      'pointer-events-none absolute inset-x-0 bottom-0 z-10 flex justify-end pr-1',
                      isChatting(chatStatus) && 'hidden',
                    )}
                  >
                    <div className="pointer-events-auto invisible group-hover/item:visible">
                      <StepInfoBubble
                        stepId={item.step.id}
                        edited={item.step.edited}
                        chatId={chatId}
                        chatShareId={chatShareId}
                      />
                    </div>
                  </div>
                )}
              </div>
            );
          })}
        </div>
      )}
    </div>
  );
};

export default ToolActivityGroup;
