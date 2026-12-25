import { useEffect, useMemo, useRef, useState } from 'react';

import useTranslation from '@/hooks/useTranslation';
import useMathCopy from '@/hooks/useMathCopy';

import { isChatting } from '@/utils/chats';
import { copyTextToClipboard } from '@/utils/clipboard';
import {
  AssistantDeliveredFileEntry,
  AssistantFileEntry,
  AssistantTextEntry,
  buildToolActivity,
} from '@/utils/toolActivity';

import {
  ChatSpanStatus,
  ChatStatus,
  EMPTY_ID,
  getFileUrl,
  MessageContentType,
  ResponseContent,
} from '@/types/chat';
import { IChatMessage, getMessageContents } from '@/types/chatMessage';

import MarkdownRenderer from '@/components/Markdown/MarkdownRenderer';
import ImagePreview from '@/components/ImagePreview/ImagePreview';
import FilePreview from '@/components/FilePreview/FilePreview';
import ToolActivityGroup from './ToolActivityGroup';
import StepInfoBubble from './StepInfoBubble';

import ChatError from '../ChatError/ChatError';
import { IconCopy, IconDownload, IconEdit } from '../Icons';
import Tips from '../Tips/Tips';
import { Button } from '../ui/button';
import { Textarea } from '../ui/textarea';

import { cn } from '@/lib/utils';

// 骨架动画组件
const SkeletonLine = ({
  width = '100%',
  height = '1rem',
  delay = '0s',
}: {
  width?: string;
  height?: string;
  delay?: string;
}) => (
  <div
    className="animate-pulse bg-muted rounded"
    style={{
      width,
      height,
      animationDelay: delay,
      animationDuration: '1.5s',
    }}
  />
);

const MessageSkeleton = () => (
  <div className="space-y-3 py-2">
    {/* 第一行较短，立即显示 */}
    <SkeletonLine width="75%" delay="0s" />
    {/* 第二行完整，立即显示 */}
    <SkeletonLine width="100%" delay="0.1s" />
    {/* 第三行中等长度 */}
    <SkeletonLine width="60%" delay="0.2s" />
    {/* 第四行较长 */}
    <SkeletonLine width="40%" delay="0.3s" />
  </div>
);

interface Props {
  message: IChatMessage;
  chatStatus: ChatStatus;
  readonly?: boolean;
  chatId?: string;
  chatShareId?: string;
  groupImageUrls?: string[];
  onEditResponseMessage?: (
    messageId: string,
    content: ResponseContent,
    isCopy?: boolean,
  ) => void;
}

const ResponseMessage = (props: Props) => {
  const {
    message,
    chatStatus,
    readonly,
    chatId,
    chatShareId,
    groupImageUrls,
    onEditResponseMessage,
  } = props;
  const { t } = useTranslation();

  // 启用数学公式复制功能（复制时保留原始 LaTeX）
  useMathCopy();

  const { id: messageId, status: messageStatus } = message;
  const content = useMemo(() => getMessageContents(message), [message.steps]);
  const activity = useMemo(() => buildToolActivity(message.steps), [message.steps]);
  const showPerStepActions = message.steps.length > 1;

  const [isTyping, setIsTyping] = useState<boolean>(false);
  const [editId, setEditId] = useState(EMPTY_ID);
  const textareaRef = useRef<HTMLTextAreaElement>(null);
  const [messageContent, setMessageContent] = useState(content);
  const [contentText, setContentText] = useState('');
  const [previewImages, setPreviewImages] = useState<string[]>([]);
  const [previewIndex, setPreviewIndex] = useState(0);
  const [isPreviewOpen, setIsPreviewOpen] = useState(false);
  const [sourceImageElement, setSourceImageElement] = useState<HTMLImageElement | null>(null);

  const handleEditMessage = (isCopyAndSave: boolean = false) => {
    const editedContent = messageContent.find((c) => c.i === editId);
    if (!editedContent) {
      setEditId(EMPTY_ID);
      return;
    }
    if (editedContent.$type === MessageContentType.text) {
      editedContent.c = contentText;
      onEditResponseMessage && onEditResponseMessage(messageId, editedContent, isCopyAndSave);
    }
    setEditId(EMPTY_ID);
  };

  const handleInputChange = (event: React.ChangeEvent<HTMLTextAreaElement>) => {
    setContentText(event.target.value);
    if (textareaRef.current) {
      textareaRef.current.style.height = 'inherit';
      textareaRef.current.style.height = `${textareaRef.current.scrollHeight}px`;
    }
  };

  const handlePressEnter = (e: React.KeyboardEvent<HTMLTextAreaElement>) => {
    if (e.key === 'Enter' && !isTyping && e.ctrlKey) {
      e.preventDefault();
      handleEditMessage();
    }
  };

  const handleToggleEditing = (id: string, text: string) => {
    setContentText(text);
    setEditId(id);
  };

  const handleCopy = (text: string) => {
    void copyTextToClipboard(text || '');
  };

  const handleImageClick = (
    imageUrl: string,
    allImages: string[],
    event: React.MouseEvent<HTMLImageElement>,
  ) => {
    const normalizedImages = allImages.length > 0 ? allImages : [imageUrl];
    const previewImageList = normalizedImages.includes(imageUrl)
      ? normalizedImages
      : [imageUrl, ...normalizedImages];

    setSourceImageElement(event.currentTarget);
    setPreviewImages(previewImageList);
    setPreviewIndex(Math.max(previewImageList.indexOf(imageUrl), 0));
    setIsPreviewOpen(true);
  };

  useEffect(() => {
    setMessageContent(structuredClone(content));
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [message.steps]);

  useEffect(() => {
    if (textareaRef.current) {
      textareaRef.current.style.height = 'inherit';
      textareaRef.current.style.height = `${textareaRef.current.scrollHeight}px`;
    }
  }, [editId]);

  // 只将外层可见文件纳入预览画廊，避免折叠的 view_image 中间图在交付后产生重复图片。
  const visibleImageUrls = [...activity.deliveredFiles, ...activity.files]
    .filter((entry) => entry.file.contentType.startsWith('image/'))
    .map((entry) => getFileUrl(entry.file));
  const previewGalleryImages =
    groupImageUrls && groupImageUrls.length > 0
      ? groupImageUrls
      : visibleImageUrls;

  const shouldShowSkeleton =
    (messageStatus === ChatSpanStatus.Pending ||
      messageStatus === ChatSpanStatus.Chatting) &&
    (!content ||
      content.length === 0 ||
      (content.length === 1 &&
        content[0].$type === MessageContentType.text &&
        !content[0].c));

  if (shouldShowSkeleton) {
    return (
      <div className="space-y-4">
        <MessageSkeleton />
      </div>
    );
  }

  const lastBlock = activity.blocks[activity.blocks.length - 1];
  const lastTextContent =
    lastBlock?.kind === 'text' ? lastBlock.entry.content : undefined;

  const renderTextEntry = (entry: AssistantTextEntry, key: string) => {
    const c = entry.content;
    const showStepInfo =
      showPerStepActions &&
      entry.isLastInStep &&
      !entry.step.edited &&
      entry.step.id;

    if (editId === c.i) {
      return (
        <div
          className="flex relative"
          onClick={(event) => event.stopPropagation()}
          key={key}
        >
          <div className="flex w-full flex-col flex-wrap rounded-md bg-muted">
            <Textarea
              ref={textareaRef}
              className="w-full h-auto outline-none resize-none whitespace-pre-wrap border-none rounded-md bg-muted"
              value={contentText}
              onChange={handleInputChange}
              onKeyDown={handlePressEnter}
              onCompositionStart={() => setIsTyping(true)}
              onCompositionEnd={() => setIsTyping(false)}
              style={{
                fontFamily: 'inherit',
                fontSize: 'inherit',
                lineHeight: 'inherit',
                padding: '10px',
                paddingBottom: '60px',
                margin: '0',
                overflow: 'hidden',
              }}
            />
            <div className="w-full flex justify-end p-3 gap-3">
              <Button
                variant="link"
                className="rounded-md px-4 py-1 text-sm font-medium"
                onClick={() => {
                  handleEditMessage(true);
                }}
                disabled={(contentText || '')?.trim().length <= 0}
              >
                {t('Save As Copy')}
              </Button>
              <Button
                variant="default"
                className="rounded-md px-4 py-1 text-sm font-medium"
                onClick={() => {
                  handleEditMessage();
                }}
                disabled={(contentText || '')?.trim().length <= 0}
              >
                {t('Save')}
              </Button>
              <Button
                variant="outline"
                className="rounded-md border border-neutral-300 px-4 py-1 text-sm font-medium text-neutral-700 hover:bg-neutral-100 dark:border-neutral-700 dark:text-neutral-300 dark:hover:bg-neutral-800"
                onClick={(e) => {
                  setContentText('');
                  setEditId(EMPTY_ID);
                  e.stopPropagation();
                }}
              >
                {t('Cancel')}
              </Button>
            </div>
          </div>
        </div>
      );
    }

    const showCursor =
      (messageStatus === ChatSpanStatus.Pending ||
        messageStatus === ChatSpanStatus.Chatting) &&
      !!lastTextContent &&
      c === lastTextContent &&
      c.$type === MessageContentType.text;

    return (
      <div key={key} className="relative group/item w-full min-w-0">
        {message.displayType === 'Raw' ? (
          <div className="prose dark:prose-invert [--tw-prose-body:#000] [--tw-prose-headings:#000] rounded-r-md flex-1 overflow-auto text-sm leading-4 font-normal py-2 px-3 group/item">
            <div className="whitespace-pre-wrap font-mono">{c.c}</div>
          </div>
        ) : (
          <MarkdownRenderer
            className="prose dark:prose-invert [--tw-prose-body:#000] [--tw-prose-headings:#000] leading-4 font-normal prose-p:text-sm prose-p:leading-4 prose-p:font-normal prose-li:text-sm prose-li:leading-4 prose-li:font-normal"
            content={c.c!}
            showCursor={showCursor}
          />
        )}
        <div className="pointer-events-none absolute inset-x-0 bottom-0 z-10 flex justify-end pr-1">
          <div className="pointer-events-auto flex items-center gap-px">
            {!isChatting(chatStatus) && !readonly && (
              <>
                {showPerStepActions && (
                  <Tips
                    side="top"
                    content={t('Copy')}
                    trigger={
                      <button
                        disabled={isChatting(messageStatus)}
                        className="invisible group-hover/item:visible rounded-full p-0.5 transition-opacity hover:opacity-60"
                        onClick={(e) => {
                          handleCopy(c.c);
                          e.stopPropagation();
                        }}
                      >
                        <IconCopy size={16} />
                      </button>
                    }
                  />
                )}
                <Tips
                  side="top"
                  content={t('Edit')}
                  trigger={
                    <button
                      disabled={isChatting(messageStatus)}
                      className="invisible group-hover/item:visible rounded-full p-0.5 transition-opacity hover:opacity-60"
                      onClick={(e) => {
                        handleToggleEditing(c.i, c.c);
                        e.stopPropagation();
                      }}
                    >
                      <IconEdit size={16} />
                    </button>
                  }
                />
              </>
            )}
            {showStepInfo && (
              <div
                className={cn(
                  'invisible group-hover/item:visible',
                  isChatting(chatStatus) && 'hidden',
                )}
              >
                <StepInfoBubble
                  stepId={entry.step.id}
                  edited={entry.step.edited}
                  chatId={chatId}
                  chatShareId={chatShareId}
                />
              </div>
            )}
          </div>
        </div>
      </div>
    );
  };

  const renderFileEntry = (entry: AssistantFileEntry, key: string) => {
    const c = entry.content;
    if (c.$type === MessageContentType.fileId) {
      return (
        <FilePreview
          key={key}
          file={entry.file}
          onImageClick={handleImageClick}
          imageGallery={previewGalleryImages}
        />
      );
    }

    const imageUrl = getFileUrl(entry.file);
    const isImage = entry.file.contentType.startsWith('image/');

    if (isImage) {
      return (
        <div
          key={key}
          className="relative rounded-md overflow-hidden"
          style={{ height: 300, maxWidth: '100%' }}
        >
          <img
            alt={t('Loading...')}
            className="h-full w-auto rounded-md cursor-pointer hover:opacity-90 transition-opacity"
            style={{ maxWidth: '100%' }}
            src={imageUrl}
            onClick={(e) =>
              handleImageClick(imageUrl, previewGalleryImages, e)
            }
          />
          {/* 蓝色激光扫描效果 */}
          <div className="absolute inset-0 pointer-events-none">
            <div
              className="absolute w-full h-1 bg-gradient-to-r from-transparent via-blue-500 to-transparent shadow-[0_0_20px_rgba(59,130,246,0.8)]"
              style={{
                animation: 'scan 2s linear infinite',
              }}
            />
          </div>
          <style jsx>{`
            @keyframes scan {
              0% {
                top: -4px;
                opacity: 0;
              }
              10% {
                opacity: 1;
              }
              90% {
                opacity: 1;
              }
              100% {
                top: 100%;
                opacity: 0;
              }
            }
          `}</style>
        </div>
      );
    }

    return (
      <div key={key} className="relative">
        <FilePreview
          file={entry.file}
          onImageClick={handleImageClick}
          imageGallery={previewGalleryImages}
          className="opacity-60 animate-pulse"
        />
      </div>
    );
  };

  const renderDeliveredFileEntry = (
    entry: AssistantDeliveredFileEntry,
    key: string,
  ) => {
    const fileName = entry.file.fileName || t('File');
    const fileUrl = getFileUrl(entry.file);

    if (entry.content.$type === MessageContentType.tempFileId) {
      return (
        <div key={key} data-testid="delivered-file" data-file-name={fileName}>
          {renderFileEntry(entry, key)}
        </div>
      );
    }

    if (entry.file.contentType.startsWith('image/')) {
      return (
        <div
          key={key}
          data-testid="delivered-file"
          data-file-name={fileName}
          className="w-fit max-w-full overflow-hidden rounded-lg border border-border bg-muted/20"
        >
          <FilePreview
            file={entry.file}
            maxHeight={300}
            className="!border-0"
            onImageClick={handleImageClick}
            imageGallery={previewGalleryImages}
          />
          <div className="flex items-center gap-2 border-t border-border/70 px-2.5 py-1.5">
            <span
              className="min-w-0 flex-1 truncate text-xs font-medium"
              title={fileName}
            >
              {fileName}
            </span>
            <a
              href={fileUrl}
              download={fileName || undefined}
              target="_blank"
              rel="noopener noreferrer"
              className="inline-flex shrink-0 items-center gap-1 rounded-md px-1.5 py-0.5 text-xs text-muted-foreground transition-colors hover:bg-muted hover:text-foreground"
              aria-label={t('Download')}
            >
              <IconDownload size={15} />
              <span>{t('Download')}</span>
            </a>
          </div>
        </div>
      );
    }

    return (
      <div key={key} data-testid="delivered-file" data-file-name={fileName}>
        <FilePreview
          file={entry.file}
          onImageClick={handleImageClick}
          imageGallery={previewGalleryImages}
        />
      </div>
    );
  };

  return (
    <>
      {/* 图片预览组件 */}
      <ImagePreview
        images={previewImages}
        initialIndex={previewIndex}
        isOpen={isPreviewOpen}
        onClose={() => setIsPreviewOpen(false)}
        sourceElement={sourceImageElement}
      />

      {/* 按原始顺序交替显示自言自语与执行摘要 */}
      {activity.blocks.map((block, blockIndex) => {
        if (block.kind === 'text') {
          return renderTextEntry(block.entry, block.key);
        }

        const isLastBlock = blockIndex === activity.blocks.length - 1;
        return (
          <ToolActivityGroup
            key={block.key}
            segment={block.segment}
            isRunning={isChatting(messageStatus) && isLastBlock}
            messageFailed={
              messageStatus === ChatSpanStatus.Failed && isLastBlock
            }
            messageId={messageId}
            messageStatus={messageStatus}
            chatStatus={chatStatus}
            showPerStepActions={showPerStepActions}
            chatId={chatId}
            chatShareId={chatShareId}
            imageGallery={previewGalleryImages}
            onImageClick={handleImageClick}
            forceExpanded={message.displayType === 'Raw'}
          />
        );
      })}

      {/* 交付文件统一显示在最终回复下方 */}
      {activity.deliveredFiles.length > 0 && (
        <div className="mt-1 space-y-1.5" data-testid="delivered-files">
          <div className="flex items-center gap-1.5 text-xs font-medium text-muted-foreground">
            <IconDownload size={14} />
            <span>{t('Delivered files')}</span>
          </div>
          <div className="flex flex-wrap items-start gap-2">
            {activity.deliveredFiles.map((entry, index) =>
              renderDeliveredFileEntry(
                entry,
                `delivered-${entry.deliveryToolCallId || 'x'}-${entry.file.id || index}`,
              ),
            )}
          </div>
        </div>
      )}

      {/* 其他可见附件（旧消息或非 deliver_file 生成的文件） */}
      {activity.files.length > 0 && (
        <div className="flex flex-wrap gap-2" data-testid="visible-files">
          {activity.files.map((entry, index) =>
            renderFileEntry(entry, `file-${entry.file.id || 'x'}-${index}`),
          )}
        </div>
      )}

      {/* 错误信息 */}
      {activity.errors.map(
        (entry, index) =>
          message.status === ChatSpanStatus.Failed && (
            <ChatError key={`error-${index}`} error={entry.content.c} />
          ),
      )}
    </>
  );
};

export default ResponseMessage;
