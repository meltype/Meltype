/* SPDX-License-Identifier: GPL-3.0-or-later */
/* Copyright (C) 2026 Meltype Contributors */

// サイトのヘッダーのナビとフッター。どのページも同じ中身にするので、HTML には空の <nav data-site-nav>・<footer data-site-footer> だけを書き、Worker がここの中身を入れる。
// 報告ダッシュボード (内部向け) は自分のナビを持ち、フッターを持たない。

type Link = { label: string; href: string; className?: string };

const LINKS: Link[] = [
  { label: "できること", href: "/#features" },
  { label: "インストール", href: "/#install" },
  { label: "使い方ガイド", href: "/guide/" },
  { label: "更新情報", href: "/#updates" },
  { label: "タイピング", href: "/typing/" },
  { label: "問題を報告する", href: "/report/", className: "nav-report" },
];

// data-download-link は、トップでは site.js が OS に合わせて書き換える
const DOWNLOAD = `<a class="btn btn-small" href="https://github.com/meltype/Meltype/releases/latest" data-download-link><svg class="ic"><use href="/assets/img/icons.svg#i-download"/></svg>ダウンロード</a>`;

/** pathname のページのナビの中身。そのページ (と、その下のページ) へのリンクに aria-current を付ける。 */
export function siteNav(pathname: string): string {
  const links = LINKS.map(({ label, href, className }) => {
    const current = !href.includes("#") && pathname.startsWith(href);
    const attributes = [
      `href="${href}"`,
      className ? `class="${className}"` : "",
      current ? 'aria-current="page"' : "",
    ].filter(Boolean);
    return `<a ${attributes.join(" ")}>${label}</a>`;
  });
  return [...links, DOWNLOAD].join("");
}

export const SITE_FOOTER = `<div class="wrap footer-inner">
  <div class="footer-brand">
    <img src="/assets/img/logo-small.png" alt="Meltype" width="120" height="60">
    <p>雪解けのように、半角/全角の壁を溶かす日本語入力。</p>
  </div>
  <ul class="footer-links">
    <li><a href="https://github.com/meltype/Meltype">GitHub</a></li>
    <li><a href="https://github.com/meltype/Meltype/releases">Releases</a></li>
    <li><a href="https://discord.gg/y44wBbBgHt">Discord</a></li>
    <li><a href="https://github.com/sponsors/yksr-melt">応援する</a></li>
    <li><a href="/guide/">使い方ガイド</a></li>
    <li><a href="/typing/">タイピング</a></li>
    <li><a href="/report/">問題を報告する</a></li>
  </ul>
  <p class="footer-copy">Copyright (C) 2026 雪代 / Yukishiro・GPL-3.0・Logo by <a href="https://github.com/Crysta1221">@Crysta1221</a></p>
</div>`;
