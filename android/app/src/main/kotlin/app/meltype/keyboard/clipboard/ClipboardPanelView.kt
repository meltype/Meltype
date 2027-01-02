// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors
package app.meltype.keyboard.clipboard

import android.content.Context
import android.content.res.Configuration
import android.graphics.Bitmap
import android.graphics.Color
import android.graphics.Outline
import android.graphics.drawable.BitmapDrawable
import android.graphics.drawable.ColorDrawable
import android.graphics.drawable.GradientDrawable
import android.graphics.drawable.StateListDrawable
import android.text.TextUtils
import android.util.TypedValue
import android.view.Gravity
import android.view.View
import android.view.ViewGroup
import android.view.ViewOutlineProvider
import android.widget.AbsListView
import android.widget.BaseAdapter
import android.widget.FrameLayout
import android.widget.HorizontalScrollView
import android.widget.ImageView
import android.widget.LinearLayout
import android.widget.ListView
import android.widget.TextView
import app.meltype.keyboard.view.Palette

private const val FILTER_GAP_DP = 7
private const val SOURCE_ICON_DP = 18
private const val SOURCE_ICON_CORNER_DP = 4f
internal const val CLIPBOARD_LIST_TOP_MARGIN_DP = 5
private const val PLACEHOLDER_CARD_COUNT = 3
private const val CARD_TOP_PADDING_DP = 8
private const val CARD_BOTTOM_PADDING_DP = 6
private const val CARD_METADATA_HEIGHT_DP = 24
private const val CARD_ACTIONS_HEIGHT_DP = 35
private const val CARD_ACTIONS_GAP_DP = 2
private const val CARD_BODY_GAP_DP = 4
private const val CARD_GAP_DP = 7
// カードに出すのは 2 行だけ。最大 20 万字ある本文の全体を、スクロール中に何度も行分割しない。
private const val CARD_TEXT_MAX_LENGTH = 1000
private const val PERMISSION_BUTTON_MIN_HEIGHT_DP = 48

/** フィルターチップ直下と先頭カードの間の余白を px で返す（縦横どちらも詰まりすぎない 5dp）。 */
internal fun clipboardListTopMarginPx(density: Float): Int =
    (CLIPBOARD_LIST_TOP_MARGIN_DP * density + 0.5f).toInt()

private fun clipboardCardBodyHeightDp(kind: String): Int? = if (kind == "image") 112 else null

/** 画像には固定の本文枠がある。その他の仮枠は 1 行の本文を目安とする。 */
internal fun clipboardCardHeightPx(kind: String, density: Float, textHeightPx: Int): Int {
    fun px(dp: Int) = (dp * density + 0.5f).toInt()
    return px(CARD_TOP_PADDING_DP) + px(CARD_BOTTOM_PADDING_DP) + px(CARD_METADATA_HEIGHT_DP) +
        px(CARD_BODY_GAP_DP) + (clipboardCardBodyHeightDp(kind)?.let(::px) ?: textHeightPx) +
        px(CARD_ACTIONS_GAP_DP) + px(CARD_ACTIONS_HEIGHT_DP)
}

/** 種別アイコンの色。ダークモードでは暗いカード面でも読める明るい色を使う。 */
internal fun clipboardKindColor(kind: String, palette: Palette): Int = when (kind) {
    "link" -> palette.accent
    "image" -> if (palette.isDark) 0xFFCFA0F5.toInt() else 0xFF9254BB.toInt()
    "rich" -> if (palette.isDark) 0xFF5BD4B8.toInt() else 0xFF16836D.toInt()
    else -> palette.subText
}

/**
 * The clipboard is another keyboard mode: no pop-up menus, no extra screen
 * height, tap the card to paste, tap an icon to perform a secondary operation.
 */
class ClipboardPanelView(
    context: Context,
    closeLayout: LayoutParams,
) : LinearLayout(context) {
    var onPick: ((HistoryClip) -> Unit)? = null
    var onAction: ((HistoryClip, String) -> Unit)? = null
    var onFilterChanged: (() -> Unit)? = null
    var onClose: (() -> Unit)? = null
    var onRequestPermission: (() -> Unit)? = null

    private val density = resources.displayMetrics.density
    private var cardRadiusPx = 0f
    private var palette = Palette.of(context)
    private val singleLineHeight by lazy {
        val metrics = label("", 13.5f, palette.text).paint.fontMetricsInt
        metrics.bottom - metrics.top
    }
    private val filters = LinearLayout(context).apply { orientation = HORIZONTAL }
    private val filterScroll = HorizontalScrollView(context).apply {
        isHorizontalScrollBarEnabled = false
        overScrollMode = View.OVER_SCROLL_NEVER
        addView(filters, LayoutParams(LayoutParams.WRAP_CONTENT, LayoutParams.WRAP_CONTENT))
    }
    private val tools = LinearLayout(context).apply {
        orientation = HORIZONTAL
        gravity = Gravity.CENTER_VERTICAL
        addView(filterScroll, LayoutParams(0, dp(29), 1f))
    }
    private val closeButton = ClipboardIconView(context, "close", palette.subText).apply {
        contentDescription = "履歴を閉じる"
        isClickable = true
        isFocusable = true
        setOnClickListener { onClose?.invoke() }
    }
    private val toolbar = LinearLayout(context).apply {
        orientation = HORIZONTAL
        addView(tools, LayoutParams(0, LayoutParams.MATCH_PARENT, 1f).apply {
            marginEnd = dp(FILTER_GAP_DP)
        })
        addView(closeButton, closeLayout)
    }
    // list の初期化中に呼ばれる Rows と updatePreviews が読むので、list より先に作る。
    private val previews = HashMap<Long, Preview>()
    private val displayState = ClipboardPanelDisplayState()
    internal var filter = "all"
        private set
    private val rows = Rows()
    // 履歴の件数には上限がないので、見える範囲のカードだけを作って使い回す。
    private val list = ListView(context).apply {
        isVerticalScrollBarEnabled = false
        divider = ColorDrawable(Color.TRANSPARENT)
        dividerHeight = dp(CARD_GAP_DP)
        // divider は最後のカードの下には付かない。
        setPadding(0, 0, 0, dp(CARD_GAP_DP))
        clipToPadding = false
        // タップはカードとその中のボタンが受け取る。ListView 自身の選択の色は出さない。
        selector = ColorDrawable(Color.TRANSPARENT)
        itemsCanFocus = true
        adapter = rows
        setRecyclerListener { view -> (view.tag as? Card)?.showPreview(null) }
        setOnScrollListener(object : AbsListView.OnScrollListener {
            override fun onScrollStateChanged(view: AbsListView, scrollState: Int) = Unit
            override fun onScroll(view: AbsListView, first: Int, visible: Int, total: Int) = updatePreviews(first, visible)
        })
    }
    private val permissionButton = label("クリップボードへのアクセスを許可する", 14f, palette.onAccent).apply {
        typeface = android.graphics.Typeface.create("sans-serif-medium", android.graphics.Typeface.NORMAL)
        gravity = Gravity.CENTER
        minimumHeight = dp(PERMISSION_BUTTON_MIN_HEIGHT_DP)
        setPadding(dp(22), dp(12), dp(22), dp(12))
        background = permissionButtonBackground()
        elevation = dpF(2f)
        contentDescription = "クリップボードへのアクセスを許可する"
        isClickable = true
        isFocusable = true
        setOnClickListener { onRequestPermission?.invoke() }
    }
    private val permissionOverlay = FrameLayout(context).apply {
        visibility = View.GONE
        addView(permissionButton, FrameLayout.LayoutParams(
            FrameLayout.LayoutParams.WRAP_CONTENT,
            FrameLayout.LayoutParams.WRAP_CONTENT,
            Gravity.CENTER,
        ).apply {
            leftMargin = dp(20)
            rightMargin = dp(20)
        })
    }
    private val contentFrame = FrameLayout(context).apply {
        addView(list, FrameLayout.LayoutParams(
            FrameLayout.LayoutParams.MATCH_PARENT,
            FrameLayout.LayoutParams.MATCH_PARENT,
        ))
        addView(permissionOverlay, FrameLayout.LayoutParams(
            FrameLayout.LayoutParams.MATCH_PARENT,
            FrameLayout.LayoutParams.MATCH_PARENT,
        ))
    }

    init {
        orientation = VERTICAL
        addView(toolbar, LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.WRAP_CONTENT))
        addView(contentFrame, LayoutParams(LayoutParams.MATCH_PARENT, 0, 1f))
        renderTabs()
    }

    /** 計測済みの候補バーにフィルターと閉じるボタンを収め、一覧の左右をキー面に揃える。 */
    internal fun alignToKeyboard(toolbarHeight: Int, sideInset: Int, keyRadiusPx: Float) {
        // 向きが変わったとき、表示中のカードと読み込み中の仮枠もキーと同じ角丸にする。
        if (cardRadiusPx != keyRadiusPx) {
            cardRadiusPx = keyRadiusPx
            for (row in list.children()) (row.background as? GradientDrawable)?.cornerRadius = cardRadiusPx
        }
        val toolbarLayout = toolbar.layoutParams as LayoutParams
        if (toolbarLayout.height != toolbarHeight) {
            toolbarLayout.height = toolbarHeight
            toolbar.layoutParams = toolbarLayout
        }
        if (tools.paddingLeft != sideInset) tools.setPadding(sideInset, 0, 0, 0)
        val topMargin = clipboardListTopMarginPx(density)
        val listLayout = list.layoutParams as FrameLayout.LayoutParams
        if (listLayout.leftMargin != sideInset || listLayout.topMargin != topMargin) {
            listLayout.setMargins(sideInset, topMargin, sideInset, 0)
            list.layoutParams = listLayout
        }
    }

    fun display(items: List<HistoryClip>?, permissionRequired: Boolean = false) {
        when (displayState.transition(items, permissionRequired)) {
            ClipboardPanelUpdate.NO_CHANGE -> return
            ClipboardPanelUpdate.REFRESH_TIME_ONLY -> for (row in list.children()) (row.tag as? Card)?.refreshTime()
            ClipboardPanelUpdate.SHOW_PERMISSION_REQUIRED,
            ClipboardPanelUpdate.SHOW_LOADING,
            ClipboardPanelUpdate.REBUILD,
            -> renderList()
        }
    }

    /** 閉じたパネルに履歴や画像を残さず、次に開くときに Core から表示する。 */
    fun close() {
        display(null)
        list.setSelection(0)
    }

    override fun onAttachedToWindow() {
        super.onAttachedToWindow()
        applyPalette(Palette.of(context))
    }

    override fun onConfigurationChanged(newConfig: Configuration) {
        super.onConfigurationChanged(newConfig)
        applyPalette(Palette.of(newConfig))
    }

    internal fun applyPalette(next: Palette) {
        if (palette == next) return
        palette = next
        closeButton.setIconColor(palette.subText)
        permissionButton.setTextColor(palette.onAccent)
        permissionButton.background = permissionButtonBackground()
        renderTabs()
        if (displayState.mode != null) {
            val first = list.firstVisiblePosition
            val top = list.getChildAt(0)?.top ?: 0
            // 作成済みのカードは前の配色なので使い回さない。
            resetRows()
            list.setSelectionFromTop(first, top)
        }
        invalidate()
    }

    override fun onDetachedFromWindow() {
        releasePreviews()
        super.onDetachedFromWindow()
    }

    private fun releasePreviews() {
        for (preview in previews.values) preview.slot.release()
        previews.clear()
    }

    /** 作成済みのカードを残さず、先頭から作り直す。 */
    private fun resetRows() {
        releasePreviews()
        list.adapter = rows
    }

    private fun renderTabs() {
        filters.removeAllViews()
        for ((id, name) in listOf(
            "all" to "すべて", "text" to "テキスト", "link" to "リンク",
            "rich" to "書式付き", "image" to "画像",
        )) {
            val active = filter == id
            filters.addView(label(name, 12f,
                if (active) palette.onAccent else palette.text).apply {
                gravity = Gravity.CENTER
                setPadding(dp(13), 0, dp(13), 0)
                background = shape(if (active) palette.accent else palette.functionKey, 14f)
                isClickable = true
                setOnClickListener {
                    if (filter == id) return@setOnClickListener
                    filter = id
                    renderTabs()
                    // 仮枠のまま絞り込みを替えたときも、枠の高さを新しい種類に合わせる。
                    resetRows()
                    display(null, permissionRequired = displayState.mode == ClipboardPanelMode.PERMISSION_REQUIRED)
                    onFilterChanged?.invoke()
                }
            }, LayoutParams(LayoutParams.WRAP_CONTENT, dp(29)).apply {
                if (filters.childCount > 0) marginStart = dp(FILTER_GAP_DP)
            })
        }
    }

    private fun renderList() {
        permissionOverlay.visibility =
            if (displayState.mode == ClipboardPanelMode.PERMISSION_REQUIRED) View.VISIBLE else View.GONE
        // 一覧の内容だけが変わったときは、スクロール位置を保つ。
        if (displayState.mode == ClipboardPanelMode.READY) rows.notifyDataSetChanged() else resetRows()
    }

    /** 読み込み中・未許可の仮枠、履歴が無いときの案内、履歴のカードを ListView に渡す。 */
    private inner class Rows : BaseAdapter() {
        override fun getCount(): Int = displayState.clips?.size?.coerceAtLeast(1) ?: PLACEHOLDER_CARD_COUNT
        override fun getItem(position: Int): HistoryClip? = displayState.clips?.getOrNull(position)
        override fun getItemId(position: Int): Long = position.toLong()
        override fun getViewTypeCount(): Int = 4
        override fun getItemViewType(position: Int): Int = when {
            displayState.clips == null -> 0
            else -> when (getItem(position)?.kind) {
                null -> 1
                "image" -> 2
                else -> 3
            }
        }

        override fun getView(position: Int, convertView: View?, parent: ViewGroup): View {
            val clip = getItem(position)
                ?: return convertView ?: if (displayState.clips == null) placeholderCard() else emptyMessage()
            val card = convertView?.tag as? Card ?: Card(isImage = clip.kind == "image")
            card.bind(clip)
            return card.view
        }
    }

    // 読込み中や未許可時はまっさらにせず、実カードと同寸の枠だけを用意して表示の揺れを防ぐ。
    private fun placeholderCard() = View(context).apply {
        background = placeholderCardBackground()
        isClickable = false
        isFocusable = false
        importantForAccessibility = View.IMPORTANT_FOR_ACCESSIBILITY_NO
        layoutParams = AbsListView.LayoutParams(LayoutParams.MATCH_PARENT,
            clipboardCardHeightPx(filter, density, singleLineHeight))
    }

    private fun emptyMessage() = label("まだ履歴がありません", 13f, palette.subText).apply {
        gravity = Gravity.CENTER
        layoutParams = AbsListView.LayoutParams(LayoutParams.MATCH_PARENT, dp(110))
    }

    /** 履歴 1 件のカード。スクロールで見えなくなると、別の履歴の表示に使い回す。 */
    private inner class Card(isImage: Boolean) {
        private lateinit var clip: HistoryClip
        private val kindIcon = ClipboardIconView(context, "clipboard", palette.subText)
        private val time = label("", 11f, palette.subText)
        private val text = if (isImage) null else label("", 13.5f, palette.text).apply {
            maxLines = 2
            ellipsize = TextUtils.TruncateAt.END
        }
        private val image = if (!isImage) null else ImageView(context).apply {
            scaleType = ImageView.ScaleType.FIT_CENTER
            background = shape(palette.solidBackground, 10f)
            contentDescription = "クリップボードの画像"
        }
        private val sourceIcon = ImageView(context).apply {
            val cornerPx = dpF(SOURCE_ICON_CORNER_DP)
            scaleType = ImageView.ScaleType.FIT_CENTER
            importantForAccessibility = View.IMPORTANT_FOR_ACCESSIBILITY_NO
            outlineProvider = object : ViewOutlineProvider() {
                override fun getOutline(view: View, outline: Outline) {
                    outline.setRoundRect(0, 0, view.width, view.height, cornerPx)
                }
            }
            clipToOutline = true
        }
        private val editButton = actionButton("edit", "編集")
        private val cleanButton = actionButton("clean", "URLのパラメータを除去")
        private val metadata = LinearLayout(context).apply {
            orientation = HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
            addView(kindIcon, LayoutParams(dp(24), dp(CARD_METADATA_HEIGHT_DP)))
            addView(time, LayoutParams(LayoutParams.WRAP_CONTENT, dp(CARD_METADATA_HEIGHT_DP)).apply {
                marginStart = dp(5)
            })
        }
        private val actions = LinearLayout(context).apply {
            orientation = HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
            val iconSize = dp(SOURCE_ICON_DP)
            addView(sourceIcon, LayoutParams(iconSize, iconSize).apply { marginEnd = dp(8) })
            addView(View(context), LayoutParams(0, 0, 1f))
            for (button in listOf(actionButton("copy", "コピー"), editButton, cleanButton,
                actionButton("delete", "削除"))) addView(button, LayoutParams(dp(40), dp(32)))
        }
        val view: View = LinearLayout(context).apply {
            tag = this@Card
            orientation = VERTICAL
            setPadding(dp(11), dp(CARD_TOP_PADDING_DP), dp(11), dp(CARD_BOTTOM_PADDING_DP))
            background = GradientDrawable().apply { setColor(palette.key) }
            isLongClickable = true
            setOnClickListener { onPick?.invoke(clip) }
            setOnLongClickListener {
                onAction?.invoke(clip, if (clip.isMedia) "copy" else "edit")
                true
            }
            addView(metadata, LayoutParams(LayoutParams.MATCH_PARENT, dp(CARD_METADATA_HEIGHT_DP)))
            addView(image ?: text, LayoutParams(LayoutParams.MATCH_PARENT,
                if (isImage) dp(requireNotNull(clipboardCardBodyHeightDp("image"))) else LayoutParams.WRAP_CONTENT).apply {
                topMargin = dp(CARD_BODY_GAP_DP)
            })
            addView(actions, LayoutParams(LayoutParams.MATCH_PARENT, dp(CARD_ACTIONS_HEIGHT_DP)).apply {
                topMargin = dp(CARD_ACTIONS_GAP_DP)
            })
            minimumHeight = clipboardCardHeightPx(if (isImage) "image" else "text", density, singleLineHeight)
            layoutParams = AbsListView.LayoutParams(LayoutParams.MATCH_PARENT,
                if (isImage) minimumHeight else LayoutParams.WRAP_CONTENT)
        }

        fun bind(next: HistoryClip) {
            clip = next
            // 画像以外の実体は種類として見せず、汎用のアイコンとファイル名で出す。
            kindIcon.setSymbol(if (clip.kind == "file") "clipboard" else clip.kind)
            kindIcon.setIconColor(kindColor(clip.kind))
            refreshTime()
            text?.text = clip.text.take(CARD_TEXT_MAX_LENGTH)
            editButton.visibility = if (clip.isMedia) View.GONE else View.VISIBLE
            cleanButton.visibility = if (clip.canCleanUrl) View.VISIBLE else View.GONE
            view.contentDescription = kindLabel(clip.kind) + "。" + clip.text.take(60) + "。タップで貼り付け"
            (view.background as GradientDrawable).cornerRadius = cardRadiusPx
            bindSourceIcon()
            if (image != null) {
                // 使い回す前の画像の読み込みが後から届いても、このカードには描かない。
                for (preview in previews.values) if (preview.card === this) preview.card = null
                val preview = preview(clip)
                preview.card = this
                showPreview(preview.bitmap)
            }
        }

        fun refreshTime() {
            time.text = relativeTime(clip.createdAt)
        }

        fun showPreview(bitmap: Bitmap?) {
            image?.setImageDrawable(bitmap?.let { BitmapDrawable(resources, it) })
        }

        private fun bindSourceIcon() {
            val sourcePackage = clip.sourcePackage
            sourceIcon.tag = sourcePackage
            val cached = sourcePackage?.let(ClipboardAppIconLoader::get)
            sourceIcon.setImageBitmap(cached)
            // 非同期読み込み中も枠を確保してガタつきを防ぎ、取得不可時のみ畳む。
            sourceIcon.visibility = if (sourcePackage == null) View.GONE
                else if (cached == null) View.INVISIBLE else View.VISIBLE
            if (sourcePackage == null || cached != null) return
            ClipboardAppIconLoader.load(context.applicationContext, sourcePackage, dp(SOURCE_ICON_DP)) { bitmap ->
                if (sourceIcon.tag == sourcePackage) {
                    sourceIcon.setImageBitmap(bitmap)
                    sourceIcon.visibility = if (bitmap != null) View.VISIBLE else View.GONE
                }
            }
        }

        private fun actionButton(action: String, title: String) = ClipboardIconView(context, action,
            if (action == "delete") palette.subText else palette.accent).apply {
            contentDescription = title
            isClickable = true
            isFocusable = true
            setOnClickListener { onAction?.invoke(clip, action) }
        }
    }

    /** 画像 1 件の縮小画像。カードより先に読み込みを始め、見えたカードに渡す。 */
    private class Preview {
        var bitmap: Bitmap? = null
        var card: Card? = null
        val slot = ClipboardThumbnailSlot<Bitmap> {
            bitmap = it
            card?.showPreview(it)
        }
    }

    private fun preview(clip: HistoryClip): Preview = previews.getOrPut(clip.id) { Preview() }.also {
        it.slot.start { request, ready -> ClipboardImageLoader.load(context.applicationContext, clip, request, ready) }
    }

    /** 前後 1 件まで先読みし、高速スクロールで離れた画像は解放する。 */
    private fun updatePreviews(first: Int, visible: Int) {
        val clips = displayState.clips.orEmpty()
        val nearby = clipboardPreviewRange(first, visible, clips.size).map(clips::get).filter { it.kind == "image" }
        val ids = nearby.mapTo(HashSet()) { it.id }
        previews.entries.removeAll { (id, preview) -> (id !in ids).also { if (it) preview.slot.release() } }
        nearby.forEach(::preview)
    }

    private fun ViewGroup.children(): List<View> = List(childCount, ::getChildAt)

    private fun relativeTime(timestamp: Long): String {
        val seconds = ((System.currentTimeMillis() - timestamp).coerceAtLeast(0)) / 1000L
        return when {
            seconds < 60 -> "今"
            seconds < 3600 -> (seconds / 60).toString() + "分前"
            seconds < 86400 -> (seconds / 3600).toString() + "時間前"
            seconds < 172800 -> "昨日"
            else -> (seconds / 86400).toString() + "日前"
        }
    }

    private fun label(value: String, size: Float, color: Int) = TextView(context).apply {
        text = value
        setTextSize(TypedValue.COMPLEX_UNIT_SP, size)
        setTextColor(color)
        gravity = Gravity.CENTER_VERTICAL
        includeFontPadding = true
    }

    private fun shape(color: Int, radius: Float) = GradientDrawable().apply {
        setColor(color)
        cornerRadius = dpF(radius)
    }

    private fun placeholderCardBackground(): GradientDrawable {
        val fill = (palette.key and 0x00FFFFFF) or 0xD9000000.toInt()
        return GradientDrawable().apply {
            setColor(fill)
            setStroke(dp(1).coerceAtLeast(1), palette.outline)
            cornerRadius = cardRadiusPx
        }
    }

    private fun permissionButtonBackground() = StateListDrawable().apply {
        addState(intArrayOf(android.R.attr.state_pressed), shape(palette.pillPressed, 24f))
        addState(intArrayOf(), shape(palette.accent, 24f))
    }

    private fun kindColor(kind: String): Int = clipboardKindColor(kind, palette)

    private fun kindLabel(kind: String): String = when (kind) {
        "link" -> "リンク"
        "image" -> "画像"
        "rich" -> "書式付き"
        // 読み上げだけの名前。画面には種類として出さない。
        "file" -> "ファイル"
        else -> "テキスト"
    }

    private fun dpF(value: Float) = value * density
    private fun dp(value: Int) = (value * density + 0.5f).toInt()
}
