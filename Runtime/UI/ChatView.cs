using System;
using System.Collections.Generic;
using SimpleTools.Online;
using UnityEngine;
using UnityEngine.UIElements;

namespace SimpleTools.UI
{
    // The chat of a ChatService in UI Toolkit: "(avatar) Name: text", each player's text in his color.
    //
    // Docked (computers): a panel with a header that collapses it to a bar; collapsed, the header shows the unread
    // count. Bubble (phones): only a round button with the unread count; tapping it opens the panel over the screen,
    // with a close button. Messages are marked read while the panel is open.
    //
    // Works without a style sheet (sizes inline, for a 1920x1080 reference panel). Classes for restyling: chat-view,
    // chat-view__header, chat-view__title, chat-view__badge, chat-view__toggle, chat-view__list, chat-view__row,
    // chat-view__avatar, chat-view__initials, chat-view__name, chat-view__text, chat-view__system, chat-view__input,
    // chat-view__send, chat-view__bubble, chat-view--collapsed, chat-view--bubble, chat-view--open.
    [UxmlElement]
    public partial class ChatView : VisualElement
    {
        public const string UssClassName = "chat-view";

        public enum Mode
        {
            Docked,
            Bubble
        }

        private readonly VisualElement _panel;
        private readonly VisualElement _header;
        private readonly Label _title;
        private readonly Label _headerBadge;
        private readonly Button _toggle;
        private readonly ScrollView _list;
        private readonly TextField _input;
        private readonly Button _send;
        private readonly Button _bubble;
        private readonly Label _bubbleBadge;
        private readonly Dictionary<PeerId, Texture2D> _avatars = new Dictionary<PeerId, Texture2D>();
        private ChatService _chat;
        private Mode _mode = Mode.Docked;
        private bool _collapsed;
        private bool _open;
        private string _sendText = "Send";
        private string _placeholder = "Write a message…";

        public ChatView()
        {
            AddToClassList(UssClassName);
            pickingMode = PickingMode.Ignore;

            _panel = new VisualElement();
            _panel.style.backgroundColor = new Color(0f, 0f, 0f, 0.72f);
            _panel.style.borderTopLeftRadius = _panel.style.borderTopRightRadius = 10;
            _panel.style.borderBottomLeftRadius = _panel.style.borderBottomRightRadius = 10;
            _panel.style.paddingLeft = _panel.style.paddingRight = 12;
            _panel.style.paddingTop = _panel.style.paddingBottom = 8;
            _panel.style.flexGrow = 1;
            Add(_panel);

            _header = new VisualElement();
            _header.AddToClassList(UssClassName + "__header");
            _header.style.flexDirection = FlexDirection.Row;
            _header.style.alignItems = Align.Center;
            _header.RegisterCallback<ClickEvent>(_ => { if (_mode == Mode.Docked) Collapsed = !Collapsed; });
            _panel.Add(_header);

            _title = new Label("Chat");
            _title.AddToClassList(UssClassName + "__title");
            _title.style.flexGrow = 1;
            _title.style.fontSize = 24;
            _title.style.unityFontStyleAndWeight = FontStyle.Bold;
            _title.style.color = Color.white;
            _header.Add(_title);

            _headerBadge = Badge();
            _header.Add(_headerBadge);

            _toggle = new Button(() =>
            {
                if (_mode == Mode.Docked) Collapsed = !Collapsed;
                else Open = false;
            });
            _toggle.AddToClassList(UssClassName + "__toggle");
            _toggle.style.fontSize = 22;
            _toggle.style.minWidth = 44;
            _header.Add(_toggle);

            _list = new ScrollView(ScrollViewMode.Vertical);
            _list.AddToClassList(UssClassName + "__list");
            _list.style.flexGrow = 1;
            _list.style.marginTop = 6;
            _panel.Add(_list);

            var inputRow = new VisualElement();
            inputRow.style.flexDirection = FlexDirection.Row;
            inputRow.style.marginTop = 6;
            _panel.Add(inputRow);

            _input = new TextField { maxLength = ChatService.MaxTextLength };
            _input.AddToClassList(UssClassName + "__input");
            _input.style.flexGrow = 1;
            _input.style.fontSize = 22;
            _input.textEdition.placeholder = _placeholder;
            // The default theme draws a light box and the game's theme may make all text white: a dark box with light
            // text is readable on the dark panel either way (borders and focus stay to the game's stylesheet)
            VisualElement box = _input.Q(className: TextField.inputUssClassName);
            if (box != null)
            {
                box.style.backgroundColor = new Color(1f, 1f, 1f, 0.1f);
                box.style.color = Color.white;
            }

            _input.RegisterCallback<KeyDownEvent>(e =>
            {
                if (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter)
                {
                    Submit();
                    e.StopPropagation();
                }
            }, TrickleDown.TrickleDown);
            inputRow.Add(_input);

            _send = new Button(Submit) { text = _sendText };
            _send.AddToClassList(UssClassName + "__send");
            _send.style.fontSize = 22;
            _send.style.color = Color.white;
            _send.style.backgroundColor = new Color(1f, 1f, 1f, 0.18f);
            inputRow.Add(_send);

            _bubble = new Button(() => Open = true);
            _bubble.AddToClassList(UssClassName + "__bubble");
            var icon = new VisualElement { pickingMode = PickingMode.Ignore };
            icon.style.position = Position.Absolute;
            icon.style.left = icon.style.top = 20;
            icon.style.right = icon.style.bottom = 20;
            icon.generateVisualContent += DrawBubbleIcon;
            _bubble.Add(icon);
            _bubble.style.width = _bubble.style.height = 88;
            _bubble.style.fontSize = 40;
            _bubble.style.borderTopLeftRadius = _bubble.style.borderTopRightRadius = 44;
            _bubble.style.borderBottomLeftRadius = _bubble.style.borderBottomRightRadius = 44;
            _bubble.style.position = Position.Absolute;
            _bubble.style.right = 0;
            _bubble.style.bottom = 0;
            _bubbleBadge = Badge();
            _bubbleBadge.style.position = Position.Absolute;
            _bubbleBadge.style.right = -4;
            _bubbleBadge.style.top = -4;
            _bubble.Add(_bubbleBadge);
            Add(_bubble);

            Refresh();
        }

        // Shown in the header
        public string Title
        {
            get => _title.text;
            set => _title.text = value;
        }

        public string SendText
        {
            get => _sendText;
            set
            {
                _sendText = value;
                _send.text = value;
            }
        }

        public string Placeholder
        {
            get => _placeholder;
            set
            {
                _placeholder = value;
                _input.textEdition.placeholder = value;
            }
        }

        public Mode DisplayMode
        {
            get => _mode;
            set
            {
                _mode = value;
                Refresh();
            }
        }

        public bool Collapsed
        {
            get => _collapsed;
            set
            {
                _collapsed = value;
                Refresh();
            }
        }

        // Bubble mode: the panel is open over the screen
        public bool Open
        {
            get => _open;
            set
            {
                _open = value;
                Refresh();
                if (value) _input.Focus();
            }
        }

        public void Bind(ChatService chat)
        {
            Unbind();
            _chat = chat;
            if (chat == null) return;
            chat.MessageAdded += OnMessageAdded;
            chat.MemberChanged += OnMemberChanged;
            chat.UnreadChanged += OnUnreadChanged;
            Rebuild();
        }

        public void Unbind()
        {
            if (_chat != null)
            {
                _chat.MessageAdded -= OnMessageAdded;
                _chat.MemberChanged -= OnMemberChanged;
                _chat.UnreadChanged -= OnUnreadChanged;
            }

            _chat = null;
            _list.Clear();
            foreach (Texture2D texture in _avatars.Values) UnityEngine.Object.Destroy(texture);
            _avatars.Clear();
        }

        private bool IsReading => _mode == Mode.Docked ? !_collapsed : _open;

        private void Submit()
        {
            if (_chat != null && _chat.Send(_input.value)) _input.value = "";
            _input.Focus();
        }

        private void Refresh()
        {
            bool bubble = _mode == Mode.Bubble;
            EnableInClassList(UssClassName + "--bubble", bubble);
            EnableInClassList(UssClassName + "--collapsed", !bubble && _collapsed);
            EnableInClassList(UssClassName + "--open", bubble && _open);
            _bubble.style.display = bubble && !_open ? DisplayStyle.Flex : DisplayStyle.None;
            _panel.style.display = !bubble || _open ? DisplayStyle.Flex : DisplayStyle.None;
            bool body = bubble || !_collapsed;
            _list.style.display = body ? DisplayStyle.Flex : DisplayStyle.None;
            _input.parent.style.display = body ? DisplayStyle.Flex : DisplayStyle.None;
            _panel.style.flexGrow = body ? 1 : 0;
            _toggle.text = bubble ? "✕" : _collapsed ? "▲" : "▼";
            if (IsReading) _chat?.MarkRead();
            UpdateBadges();
        }

        private void UpdateBadges()
        {
            int unread = _chat?.Unread ?? 0;
            string text = unread > 99 ? "99+" : unread.ToString();
            _headerBadge.text = text;
            _bubbleBadge.text = text;
            _headerBadge.style.display = unread > 0 && _mode == Mode.Docked && _collapsed ? DisplayStyle.Flex : DisplayStyle.None;
            _bubbleBadge.style.display = unread > 0 ? DisplayStyle.Flex : DisplayStyle.None;
        }

        private void Rebuild()
        {
            _list.Clear();
            if (_chat == null) return;
            foreach (ChatMessage message in _chat.History) _list.Add(Row(message));
            ScrollToEnd();
            Refresh();
        }

        private void OnMessageAdded(ChatMessage message)
        {
            bool atEnd = _list.verticalScroller.value >= _list.verticalScroller.highValue - 4f;
            _list.Add(Row(message));
            while (_list.contentContainer.childCount > _chat.MaxHistory) _list.contentContainer.RemoveAt(0);
            if (atEnd || message.IsLocal) ScrollToEnd();
            if (IsReading) _chat.MarkRead();
        }

        // A profile arrived late (name, color or avatar): redraw the rows
        private void OnMemberChanged(ChatMember member)
        {
            if (_avatars.TryGetValue(member.Peer, out Texture2D old))
            {
                UnityEngine.Object.Destroy(old);
                _avatars.Remove(member.Peer);
            }

            Rebuild();
        }

        private void OnUnreadChanged(int unread) => UpdateBadges();

        private void ScrollToEnd()
        {
            _list.schedule.Execute(() => _list.scrollOffset = new Vector2(0f, float.MaxValue));
        }

        private VisualElement Row(ChatMessage message)
        {
            var row = new VisualElement();
            row.AddToClassList(UssClassName + "__row");
            row.style.flexDirection = FlexDirection.Row;
            row.style.alignItems = Align.FlexStart;
            row.style.marginBottom = 4;
            if (message.IsSystem)
            {
                var system = new Label(message.Text);
                system.AddToClassList(UssClassName + "__system");
                system.style.fontSize = 20;
                system.style.color = new Color(1f, 1f, 1f, 0.6f);
                system.style.unityFontStyleAndWeight = FontStyle.Italic;
                system.style.whiteSpace = WhiteSpace.Normal;
                row.Add(system);
                return row;
            }

            ChatMember sender = message.Sender;
            row.Add(Avatar(sender));
            Color color = sender.Color;
            var name = new Label(sender.Name + ":");
            name.AddToClassList(UssClassName + "__name");
            name.style.fontSize = 22;
            name.style.color = color;
            name.style.unityFontStyleAndWeight = FontStyle.Bold;
            name.style.marginRight = 6;
            name.style.flexShrink = 0;
            row.Add(name);
            var text = new Label(message.Text);
            text.AddToClassList(UssClassName + "__text");
            text.enableRichText = false;
            text.style.fontSize = 22;
            text.style.color = color;
            text.style.whiteSpace = WhiteSpace.Normal;
            text.style.flexShrink = 1;
            text.style.flexGrow = 1;
            row.Add(text);
            return row;
        }

        private VisualElement Avatar(ChatMember member)
        {
            const float Size = 30f;
            var avatar = new VisualElement();
            avatar.AddToClassList(UssClassName + "__avatar");
            avatar.style.width = avatar.style.height = Size;
            avatar.style.flexShrink = 0;
            avatar.style.marginRight = 8;
            avatar.style.borderTopLeftRadius = avatar.style.borderTopRightRadius = Size / 2f;
            avatar.style.borderBottomLeftRadius = avatar.style.borderBottomRightRadius = Size / 2f;
            avatar.style.overflow = Overflow.Hidden;
            Texture2D texture = AvatarTexture(member);
            if (texture != null)
            {
                avatar.style.backgroundImage = texture;
                return avatar;
            }

            Color color = member.Color;
            avatar.style.backgroundColor = new Color(color.r * 0.45f, color.g * 0.45f, color.b * 0.45f, 1f);
            var initials = new Label(Initials(member.Name));
            initials.AddToClassList(UssClassName + "__initials");
            initials.style.fontSize = 14;
            initials.style.color = Color.white;
            initials.style.unityTextAlign = TextAnchor.MiddleCenter;
            initials.style.flexGrow = 1;
            avatar.Add(initials);
            return avatar;
        }

        private Texture2D AvatarTexture(ChatMember member)
        {
            if (member.Avatar == null) return null;
            if (_avatars.TryGetValue(member.Peer, out Texture2D cached)) return cached;
            var texture = new Texture2D(2, 2);
            if (!texture.LoadImage(member.Avatar))
            {
                UnityEngine.Object.Destroy(texture);
                return null;
            }

            _avatars[member.Peer] = texture;
            return texture;
        }

        // A speech bubble: rounded box with a tail at the bottom left
        private static void DrawBubbleIcon(MeshGenerationContext context)
        {
            Rect r = context.visualElement.contentRect;
            if (r.width <= 0f || r.height <= 0f) return;
            Painter2D p = context.painter2D;
            float w = r.width;
            float h = r.height * 0.78f;
            float radius = h * 0.3f;
            p.fillColor = Color.white;
            p.BeginPath();
            p.MoveTo(new Vector2(radius, 0f));
            p.LineTo(new Vector2(w - radius, 0f));
            p.ArcTo(new Vector2(w, 0f), new Vector2(w, radius), radius);
            p.LineTo(new Vector2(w, h - radius));
            p.ArcTo(new Vector2(w, h), new Vector2(w - radius, h), radius);
            p.LineTo(new Vector2(w * 0.42f, h));
            p.LineTo(new Vector2(w * 0.12f, r.height));
            p.LineTo(new Vector2(w * 0.2f, h));
            p.LineTo(new Vector2(radius, h));
            p.ArcTo(new Vector2(0f, h), new Vector2(0f, h - radius), radius);
            p.LineTo(new Vector2(0f, radius));
            p.ArcTo(new Vector2(0f, 0f), new Vector2(radius, 0f), radius);
            p.ClosePath();
            p.Fill();
        }

        public static string Initials(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "?";
            string[] words = name.Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            string first = words[0].Substring(0, 1);
            return (words.Length > 1 ? first + words[words.Length - 1].Substring(0, 1) : first).ToUpperInvariant();
        }

        private static Label Badge()
        {
            var badge = new Label();
            badge.AddToClassList(UssClassName + "__badge");
            badge.style.backgroundColor = new Color(0.85f, 0.15f, 0.15f, 1f);
            badge.style.color = Color.white;
            badge.style.fontSize = 18;
            badge.style.unityFontStyleAndWeight = FontStyle.Bold;
            badge.style.minWidth = 30;
            badge.style.height = 30;
            badge.style.unityTextAlign = TextAnchor.MiddleCenter;
            badge.style.borderTopLeftRadius = badge.style.borderTopRightRadius = 15;
            badge.style.borderBottomLeftRadius = badge.style.borderBottomRightRadius = 15;
            badge.style.paddingLeft = badge.style.paddingRight = 6;
            badge.style.marginRight = 6;
            return badge;
        }
    }
}
