# 文档索引

> 根目录的 [README](../README.md) 放「项目简介 + 快速开始 + 工具一览」；**每个工具的详细说明都在这里**，
> 一页一个，和 GitHub Wiki 的用法一样（都在仓库里，跟着版本走，不用另外维护一套网页）。

## 工具说明

| 工具 | 一句话 | 详细说明 |
| --- | --- | --- |
| 🎵 音频工具 | 视频转音频（MP3 / FLAC / 原样提取）+ 分段视频合成（m3u8 / ts → mp4/mkv） | [tools/audio-tools.md](tools/audio-tools.md) |
| 🖼️ 视频转 GIF | 把视频文件截取一段转成 GIF 动图：可设起始时间 / 时长 / 帧率 / 宽度 / 颜色数 / 抖动，FFmpeg 两遍调色板编码，颜色准、体积小 | [tools/video-to-gif.md](tools/video-to-gif.md) |
| 🎥 录屏 / GIF | 用 FFmpeg 的 gdigrab 录屏：全屏 / 框选区域 / 指定窗口 → GIF 或 MP4 / MKV / MOV / AVI / WebM（H.264 / H.265 / AV1 / VP9 / MPEG-4 / MJPEG 编码器可选，画质或码率可调）；支持麦克风 + 系统声音、摄像头预览与屏幕叠加、可自定义全局快捷键，也能截 PNG | [tools/screen-recorder.md](tools/screen-recorder.md) |
| 📷 截图工具 | Snipaste 风格截图：冻结全屏后框选，拖动 / 缩放选区、放大镜取色；矩形 / 椭圆 / 箭头 / 直线 / 画笔 / 荧光笔 / 文字 / 序号 / 马赛克 / 模糊 / 橡皮擦 / 撤销重做 / OCR，支持复制 / 保存 / 贴图、历史、贴图组、压缩档位与四条全局快捷键 | [tools/screenshot.md](tools/screenshot.md) |
| ✏️ 屏幕画笔 | Epic Pen 风格桌面透明批注：画笔 / 荧光笔 / 橡皮 / 直线 / 矩形 / 椭圆 / 箭头 / 文字，白板 / 黑板、额外调色板、撤销重做与四条全局快捷键；可被截图工具捕获 | [tools/screen-pen.md](tools/screen-pen.md) |
| 🗜️ 压缩器 | 图片 / 音频 / 视频批量压缩：轻度 / 标准 / 极限 / 超糊 / 全损 / 随缘六档，自动识别文件，支持拖入、进度、取消和输出目录 | [tools/compressor.md](tools/compressor.md) |
| ✂️ 剪辑工具 | 简易视频 / GIF 剪辑：时间轴缩略图定位、起止裁剪、多片段按顺序拼接，导出 MP4 / MKV / MOV / AVI / WebM 或 GIF，可生成低清预览片段确认效果 | [tools/media-editor.md](tools/media-editor.md) |
| 🎬 视频 / 音乐播放器 | 本地播放器：播放列表、循环随机、可调步长的快进快退 | [tools/media-player.md](tools/media-player.md) |
| 🖼️ 图片连续阅读器 | 把一个文件夹的图片首尾相接成一条长带（无缝、无间距），滚轮连续看条漫 / 长图 / 漫画；六种阅读方式（连续滚动三种方向 / 双页翻页左右 / 单页浏览），支持缩放、自由拖拽、拖动惯性 / 滚轮惯性、F11 全屏沉浸阅读（工具条自动隐藏）、🕘 最近浏览（上限可调）、双击图片打开与三层图片边框；**排序（页序 / 名称 / 修改日期 / 大小 + 正逆序）**与**📄 一键转 PDF**（一张一页、按排序拼接，JPEG 无损嵌入 / 透明合成白底） | [tools/picture-viewer.md](tools/picture-viewer.md) |
| 📄 PDF 阅读器 | 简单 PDF 阅读器：纵向 / 横向连续滚动 + 双页并排一次翻两页，支持缩放、Ctrl+F 文字搜索、书签目录、双页页面间距、拖动惯性 / 滚轮惯性、自动记住每本 PDF 上次阅读位置、页码跳转、🕘 最近浏览（上限可调）、F11 全屏沉浸阅读（工具条自动隐藏）与双击 .pdf 关联；只读不改原文件 | [tools/pdf-reader.md](tools/pdf-reader.md) |
| 📘 Word 阅读器 | 只读浏览 `.docx`：标题大纲、字符格式、列表、表格、图片、超链接、页眉页脚、脚注 / 尾注、批注面板、修订视图，50% ~ 300% 缩放、Ctrl+F 查找（区分大小写 / 表格内）、复制全文、打印、导出 HTML / 纯文本、自动记住阅读位置、🕘 最近打开、拖入即开；手写 OOXML 解析，不改原文件 | [tools/word-viewer.md](tools/word-viewer.md) |
| 📊 Excel 阅读器 | 只读浏览 `.xlsx`：工作表页签、列宽 / 行号 / 列标题、数字 / 日期 / 百分比格式、合并单元格、字体与填充色、冻结窗格还原、自动行高 / 换行、显示公式、超链接单元格、行列标题高亮，Ctrl+F 查找单元格、右键复制值 / 公式 / 地址、自动记住工作表与阅读位置；手写 OOXML 解析，只显示公式缓存值、不改原文件 | [tools/excel-viewer.md](tools/excel-viewer.md) |
| 📽️ PPT 阅读器 | 只读浏览 `.pptx` / `.pptm` / `.ppsx`：幻灯片原样还原（文字 / 图片 / 表格 / 形状 / 背景 / 主题色）、缩略图导航、25% ~ 400% 缩放与适应窗口、演讲者备注、Ctrl+F 查找、复制本页文字、F5 全屏放映、最近打开、阅读位置记忆、文件关联（⚙ 设置里勾选后双击演示文稿直接打开）；手写 OOXML 解析，不装 Office、不改原文件 | [tools/ppt-viewer.md](tools/ppt-viewer.md) |
| ⚡ Flash 下载器 | 4399 / 7k7k / 17yy / ArmorGames / Kongregate 小游戏下载到本地离线玩 | [tools/flash-downloader.md](tools/flash-downloader.md) |
| 💬 联机聊天室 | 主机开端口、客户端连进来，局域网 / 内网穿透都能用，带流量上限；房间内还能开**群语音 / 群视频通话**（最多 8 人，媒体复用同一个端口），也能**按住说话发语音消息**（自动转 MP3、气泡显示秒数、**可拖进度条反复听**、计入文件流量上限） | [tools/chat-room.md](tools/chat-room.md) |
| 🌐 网页浏览器 | Chromium 内核（WebView2）多标签：上方 / 左侧标签栏、前进后退刷新、网页右键刷新、会话恢复（懒加载）、历史记录 / 下载 / 书签 / 资源嗅探侧栏、页面缩放（Ctrl+滚轮）、主页与清空记录 | [tools/browser.md](tools/browser.md) |
| 📮 邮件推送 | 写一封带格式的邮件再交给邮件推送 API（Resend `POST /emails`）：富文本 / HTML 源码、附件、发送前预览、返回 id 与投递状态查询；API Key 用 DPAPI 加密 | [tools/mail-sender.md](tools/mail-sender.md) |
| 📬 邮箱代收 | 用 IMAP 把 Gmail / QQ / 163 / 126 / Outlook 等多个邮箱的**收件箱 / 已发送 / 垃圾箱**收到一起看（只读，不改已读 / 不删邮件）：账号文件夹导航、合并列表、关键词搜索、HTML 富文本预览（图片 / 表格 / 边框，Ctrl+滚轮缩放，可切纯文本）、附件打开 / 保存 / 全部保存 / 拖到桌面、按日期 / 发件人 / 收件人 / 主题 / 账号 / 附件 / 优先级 / 未读 / 大小排序；账号 / 代理 / 日志都是弹窗，授权码 / 应用专用密码用 Windows DPAPI 加密保存；可自动跟随 Windows 系统代理 | [tools/mail.md](tools/mail.md) |
| 🏷️ 批量重命名 | 规则清单 + 预览 + 两阶段改名 + 撤销 | [tools/batch-rename.md](tools/batch-rename.md) |
| 📝 文本编辑器 | 多标签文本 / 代码编辑（AvalonEdit）：语法高亮、查找替换、编码与换行自动识别、界面缩放 | [tools/text-editor.md](tools/text-editor.md) |
| 📔 日记本 | 写日记：富文本（加粗 / 颜色 / 标题 / 列表 / 图片）和普通文本两种写法，边写边自动保存；历史按日期排、可搜索、可记心情 | [tools/diary.md](tools/diary.md) |
| ⛅ 天气预报 | 查城市的实时天气与未来预报：当前温度 / 体感 / 湿度 / 风向风力 / 气压 / 云量，未来 7 天与逐小时趋势、日出日落；收藏多城市一键切换，断网自动显示上次缓存；数据来自 Open-Meteo 免费接口，无需 API Key，中文城市搜索 | [tools/weather.md](tools/weather.md) |
| 🎧 osu! 下图器 | 搜谱面集、批量下 `.osz` | [tools/map-downloader.md](tools/map-downloader.md) |
| 🎼 osu!mania 谱面编辑器 | 边听边摆 note（普通键 / LN / 右键删），音频设备位置精确同步，大量 note 自绘不卡 | [tools/osu-mania-editor.md](tools/osu-mania-editor.md) |
| 🎹 osu! Key 转换器 | 低键数 mania 谱面「复制列 / 插空白列」加成高键数（2~10 可选） | [tools/osu-key-converter.md](tools/osu-key-converter.md) |
| 🍜 osu! LN 转换器 | 按 14 档强度把普通键改成 LN（长条），可选保留原 LN / 修尾巴 | [tools/osu-ln-transformer.md](tools/osu-ln-transformer.md) |
| ⭐ osu! 等级计算器 | 拖入 mania 谱面算星数与等级，结果表随行数向下延伸、可按任意列正 / 逆序排序；等级按 8K 谱面拟合（只对 8K 有参考意义），SR 通用 | [tools/osu-level-calculator.md](tools/osu-level-calculator.md) |
| 🎹 KPS 按键统计 | 实时 KPS / 每键计数器 / 键位可视化 + 透明置顶 Overlay（支持强制置顶）；4K~8K 预设、改键、单键图片、音符效果、键音、全局热键（功能灵感来源 DmNote，独立重写） | [tools/kps.md](tools/kps.md) |
| 🐟 Live2D 桌宠 | 内置 Live2D 模型测试台 + 桌面宠物：参数 / 部件 / 动作 / 表情 / 物理逐项调试，透明置顶、可拖动、眼睛跟随鼠标、点击穿透，桌宠窗口最大 2000 宽且可高过屏幕（滚轮以鼠标为中心缩放） | [tools/live2d.md](tools/live2d.md) |
| 📌 屏幕贴纸 | 把任意图片贴到桌面上：每张一个独立透明窗口，多选 / 拖入 / 剪贴板贴图，按图片原始尺寸出现；GIF / APNG / 动图 WebP 完整动画并可调播放速度（按真实内容识别格式）；自由拖动 / 四边四角自由拉伸（Shift 等比）/ 滚轮缩放 / 调层级 / 单独强制置顶，支持单张 / 批量恢复默认，带最近使用与贴纸管理 | [tools/screen-sticker.md](tools/screen-sticker.md) |
| ⚫ 联机五子棋 | 开 TCP 房间和朋友下五子棋：可选禁手（三三 / 四四 / 长连）、悔棋、聊天；**电脑对手（四档难度）** | [tools/gomoku.md](tools/gomoku.md) |
| 🀄 联机象棋 | 开 TCP 房间下中国象棋：自由摆棋 + 一键默认开局、让子 / 让先、中文记谱；**电脑对手（四档难度）** | [tools/xiangqi.md](tools/xiangqi.md) |
| ⚫ 围棋 | 标准围棋：提子 / 禁自杀 / 禁打劫 / 停一手，9·13·19 路 + 可调贴目，中国规则数子；**电脑对手（四档）**；局域网联机 + 观战 + 换人 | [tools/go.md](tools/go.md) |
| ⭐ 跳棋 | 六芒星 121 格，2/3/4/6 人（5 人无合法排布）；自己选角、第一个选的人定组合；跳与连跳、可选走一格；占满对面角获胜；防卡出生点；让棋；电脑对手 | [tools/checkers.md](tools/checkers.md) |
| ✈️ 飞行棋 | 四色自选座位（可退出让位）；可开关规则：掷 6 起飞 / **掷 5 也能起飞** / 掷 6 再掷 / **精确到终点** / 踩子踢回家 / **飞行线踢子**；局域网联机 | [tools/ludo.md](tools/ludo.md) |
| 🃏 斗地主 | 经典斗地主：叫地主 / 出牌 / 炸弹翻倍；三种发牌模式（经典 / 双副牌炸弹多 / 底牌明牌）；局域网 3 人联机 + 排队换人；**电脑对手（四档难度）** | [tools/doudizhu.md](tools/doudizhu.md) |
| 🎖️ 军棋 | 陆战棋：司令到工兵 + 地雷 / 炸弹 / 军旗，暗棋自动裁判、铁路走子、工兵拐弯、行营安全；**二人军棋与四国军棋**（四国：13×13 十字棋盘、对家同盟、夺两面军旗）；局域网联机 + 排队换人；**电脑对手（四档难度）** | [tools/junqi.md](tools/junqi.md) |
| 📨 Spug 验证码测试 | 联调 Spug 推送助手（push.spug.cc）的短信 / 邮箱验证码模板：发验证码、本地比对验证；推送 URL 是调用凭证，别外传 | [tools/spug-captcha.md](tools/spug-captcha.md) |
| 🖱️ 右键菜单管理 | 列出资源管理器右键菜单里的项目（所有文件 / 文件夹 / 文件夹空白处 / 驱动器 / 桌面背景），搜索 + 位置 / 类型筛选后一键隐藏、随时恢复；还能**删除残留菜单（删前自动备份 .reg，HKLM 弹 UAC）**与**添加「用 XX 打开」**（指定后缀 / 文件夹 / 所有文件）；隐藏 / 添加只写当前用户注册表（HKCU）、不需要管理员权限，系统关键项不可隐藏 / 删除 | [tools/context-menu-manager.md](tools/context-menu-manager.md) |
| 📦 压缩包工具 | 拖入即用：解压 RAR（RAR4/RAR5）/ ZIP / 7Z / TAR / TAR.GZ / TAR.BZ2 / TAR.XZ / TAR.ZST / GZ / BZ2 / XZ / ZST（支持密码、旧版 GBK 文件名、批量、进度、取消、路径穿越防护）；压缩成 ZIP / 7Z。**RAR 因版权原因只能解、不能压** | [tools/archive.md](tools/archive.md) |
| 🗂️ 打开方式 | 把本工具登记进 Windows 右键「打开方式」：**按文件类型自动分流 / 以文本方式 / 以压缩包方式** 3 个入口；PDF / 图片 / Word / Excel / PPT / 压缩包 / 音视频 / 文本自动找对应工具；开关在主页设置（只有 Release / 发布版可开），关掉后启动自动清理旧条目；只写 HKCU、不需要管理员 | [tools/open-with.md](tools/open-with.md) |
| ⬆️ 软件升级器 | 用系统自带的 winget 读出本机已安装应用与可用版本；逐个勾选 / Ctrl·Shift 多选行 / 全选 / 全不选 / 反选后一键批量升级，带搜索过滤、升级前确认、逐个进度与日志、可取消；包 Id 白名单校验、扫描只读、不需要管理员 | [tools/software-updater.md](tools/software-updater.md) |
| 🧩 应用管理器 | 仿 Windows「设置 → 应用 → 安装的应用」：列出注册表里登记的桌面应用（名称 / 发布者 / 版本 / 占用大小 / 安装日期 / 所在盘），按驱动器筛选、按名称·安装日期·占用大小·发布者排序并切正逆序，每行右侧直接「卸载」「修改」（走应用自己登记的入口，确认后执行，完成自动重扫）；只读注册表 | [tools/app-manager.md](tools/app-manager.md) |
| 💽 磁盘分析器 | 仿 TreeSize：扫描任意磁盘 / 文件夹，目录树 + 饼图 / 矩形树图看清空间被谁占了；再按**文件类型 / 最大的文件 / 临时文件 / 重复文件 / 最旧的文件**分类清理，右键可定位、复制路径、算 SHA-256、删除（默认进回收站，盘符根与系统目录禁删）；CSV 导出 Excel 直开；原「AppData 清理」已并入第二个页签 | [tools/disk-analyzer.md](tools/disk-analyzer.md) |
| 🧹 AppData 清理 | 扫描 `%LOCALAPPDATA%` / `%APPDATA%` / LocalLow，按大小 / 修改时间 / 匹配应用展示；支持全局 AI 联网分析文件用途和删除风险，分析记录在文件还在时一直保留，删除默认进回收站，系统保护目录禁止删除 | [tools/appdata-cleaner.md](tools/appdata-cleaner.md) |
| 🚀 软件启动器 | 把常用的 exe / 快捷方式收进图标墙，双击启动；右侧看软件全名 / 目标路径 / 版本 / 大小，可重命名、换图标、删除，一键清空失效快捷方式与已卸载的软件；勾选的程序还能随工具集一起启动 | [tools/launcher.md](tools/launcher.md) |
| 🖥️ 任务管理器 | 系统 CPU / 内存 / GPU / 逐块物理硬盘读写实时监测 + 底部 CPU / 内存 / GPU / 磁盘 实时折线走势 + 进程列表（可拖列宽、点列头排序、默认按前台 / 后台 / 系统应用分组且分组头可折叠，列头带整机总占用；搜索支持名称 / PID / 端口且空格分词）+ 进程详情与结束任务（Process.Kill → taskkill → wmic 三级后备）；需要管理员权限时按需弹 UAC 重启提权 | [tools/task-manager.md](tools/task-manager.md) |
| 🚀 开机启动管理 | 管理随 Windows 启动的程序：扫描注册表 Run / RunOnce 与「启动」文件夹，可启用 / 禁用（写 StartupApproved）/ 删除 / 打开位置 / 复制命令；系统级项目需管理员权限，可一键 UAC 重启 | [tools/startup-manager.md](tools/startup-manager.md) |
| 😆 表情包收藏夹 | 收藏图片，单击即复制并粘贴到 QQ 聊天框；自动检测 / 校验目标会话、可选自动发送（随机 0.5~1.5 秒延迟），也能切换成只复制到剪贴板 | [tools/meme-board.md](tools/meme-board.md) |
| 🧮 计算器 | 科学计算器：表达式直接输入、边打边出结果；整数 / 有限小数走任意精度精确计算（100!、2^1000、超大整数四则都不丢位），三角函数 / 反三角 / 双曲 / 对数 / 阶乘 / 常量，角度制与弧度制切换，结果有效位数可调；历史记录点选回填并自动保存；Ans、复制结果。另有**辈分计算**（点关系链出亲属称谓，含对方怎么叫你，北方 / 南方两套叫法）与**日期计算**（两日期相差多少天 / 某天加·减 N 天是哪天 / 拆成几年几个月几天） | [tools/calculator.md](tools/calculator.md) |
| 🎲 随机数生成器 | 可调下限 / 上限 / 精确度生成随机数，数值用任意精度十进制精确表示（超大整数与超细步长都不丢位、不出浮点尾巴）；可调个数、去重、排序、分隔符，一键复制 | [tools/random-number.md](tools/random-number.md) |
| 🔢 数字转换器 | 一个数字转出各种写法：中文小写 / 大写、人民币金额大写与小写（支票 / 转款备注）、英文念法（one thousand / a thousand）、序数词、罗马数字、千分位、二·八·十六进制、科学计数法、逐位念号码；也能把「壹拾贰圆叁角肆分」读回 12.34 | [tools/number-converter.md](tools/number-converter.md) |
| 📈 函数绘图 | 同时画多条函数曲线：每条可单独设定义域 / 颜色 / 显示开关；拖动平移、滚轮缩放、双击复位，网格与坐标轴可隐藏；自动求点——光标处实时读数、输入 x 求所有函数值、按范围自动生成点值表 | [tools/function-plot.md](tools/function-plot.md) |
| 🧪 框架示例 | 开发用模板（Data/Config 轮子演示，可整目录删除） | [tools/sample-framework.md](tools/sample-framework.md) |
| 🐍 贪吃蛇 | 共享果 / 大混战两种玩法、九档 AI、按住加速、边缘规则、局域网联机 | [tools/snake.md](tools/snake.md) |
| 🔢 2048 | 4×4 数字合成：单步 / 连锁合并可切，传统 / 道具两种模式，六种道具，最高分按模式记录 | [tools/2048.md](tools/2048.md) |
| 🧱 俄罗斯方块 | 经典 10×20 俄罗斯方块：7-bag 出块、SRS 旋转 + 墙踢、幽灵落点预览、暂存（Hold）、接下来 3 块；消行得分升级、等级越高落得越快，最高分自动记住；**局域网 1 对 1 联机**（垃圾行互攻 / 各自计分）+ **观战**（最多 8 人，能看不能操作） | [tools/tetris.md](tools/tetris.md) |
| 🎹 VSRG | 竖直下落式音游：拖 `.osz` 导入 osu!mania 谱面（只认 mode 3）成 `Mapset` 谱面集，**1K~10K** 都能玩；判定档（数量 / 名字 / 窗口 / 准确率权重）可自定义与排序、Standard 四档不可删，面条尾判可开关并设宽度乘数；音频偏移 / 滚动速度 / 每轨键位可调；选歌 / 设置 / 游玩 / 结算四界面，可全屏游玩、`Esc` 暂停；退出当前歌曲可选直接回选歌或进结算；结算显示准确率与最大 combo（不做评级、不记历史最佳） | [tools/vsrg.md](tools/vsrg.md) |
| 🕐 全球时钟 | 一页看多个城市的当前时间：表盘 / 列表两种视图，显示日期星期、与本地时差、跨日角标（明天 / 昨天）、昼夜状态与夏令时；内置城市库（中英文 / 国家名都能搜）+ 自定义 UTC 偏移、拖动排序、锁定防手滑、删除后 6 秒内撤销 | [tools/world-clock.md](tools/world-clock.md) |
| ⏱️ 秒表 | 开始 / 暂停 / 停止 / 计次，大号数字；三条**全局快捷键**（任何程序前面都能按，可改键 / 拆分合并 / 单独禁用），后台按快捷键时按这个工具自己设的通道与角落弹通知；开始 / 暂停 / 停止三段提示音各自可设（系统音或自定义 wav） | [tools/stopwatch.md](tools/stopwatch.md) |
| 📅 日历 | 月视图日历：上/下月、回今天、点选某天，键盘可翻；周末高亮、可设每周从周日起、可只显示本月。窗口右上角也显示日期时间（跟随全球时钟选定时区），点一下弹出小日历 | [tools/calendar.md](tools/calendar.md) |
| 🔔 通知管理 | 自动记录所有工具发过的通知（快捷键操作、秒表、以后新加的工具都自动进来）：按来源 / 类型筛选、搜关键词、逐条删除、一键清空；可设上限与是否重启后还在 | [tools/notification-log.md](tools/notification-log.md) |
| ⏳ 倒计时 | 任意时长倒计时（`90` / `5:30` / `1:02:03` / `1h30m` 都认）+ 快捷预设；开始 / 暂停 / 重置 / +1 分钟；进度环；**四个动作都能设全局快捷键**（默认 `Ctrl+Alt+D` 立刻开始）；到点一定弹通知并响铃 | [tools/countdown.md](tools/countdown.md) |
| ⏰ 闹钟 | 多个闹钟 + 按星期重复（工作日 / 每天 / 自选，都不勾 = 只响一次）+ 备注 + **贪睡**；列表显示「下次响铃 · 还有多久」；点时间展开编辑；到点弹通知并响铃（可反复播放直到停止）；关掉页面也照样响 | [tools/alarm.md](tools/alarm.md) |
| 🔤 文本转换器 | 大小写 / 繁简 / 火星文 / 圈字 / 全角 / 花体 / 倒置 / Emoji（牛马 → 🐮🐴）/ 同音字 / Base64 / URL / 摩斯 / 去空格去重等 20+ 种转换；**自己绑快捷键，选中任何程序里的文字按一下就就地转换**（复制 → 转换 → 粘贴 → 还原剪贴板） | [tools/text-converter.md](tools/text-converter.md) |

> 所有工具都已归入主页的 13 个分类：🎬 媒体 / 📖 文档 / 🗂️ 文件 / 🌐 网络 / 🖥️ 桌面 / 🛠️ 系统 /
> ⏰ 时间 / 🧮 数学 / 🌿 生活 / 🎵 音游工具 / 🎲 棋牌 / 🎮 游戏 / 🧪 开发。
> 点类别卡片进类别页，再点工具卡片打开；顶部面包屑可点回上一级。联机棋牌的具体联机方式见各自那一页的「怎么联机」。

## 通用说明

| 内容 | 位置 |
| --- | --- |
| **AI 设置（全局 API Key / 模型 / 按工具启用）** | [tools/ai-settings.md](tools/ai-settings.md) |
| 主页的搜索 / 排序 / 标签（3 行横向滚动、可展开 / 可隐藏）、**多级分类导航（类别页 + 可点击面包屑）**、**主页设置页面**（外观模式 / 六套界面风格 / 云间天上云朵速度与密度 / **渲染显卡（GPU）** / 配色方案 / 主页显示 / 自动与点击特效 / 粒子颜色 / **应用内光标 + 背景图 / 光标图历史** / **左侧快捷功能栏** / **工具标签页（上方 / 左侧）** / 清理缓存 / 重建配置 / 界面布局 / **配置导入导出（设置 + 表情图打包成 zip）**）、**工具页区块可拖拽（分隔条自动记忆 + 恢复默认布局）**、自定义标题栏、**Data / Config / Cache 目录约定** | [shell.md](shell.md) |
| 构建 / 运行 / 发布 / 自检 | [../README.md](../README.md)（快速开始 / 文档） |
| 改代码前先看：**精简开发入口地图**（流程 / 硬性规则 / 找东西） | [../AGENTS.md](../AGENTS.md) |

## 开发者文档

踩坑细节按需查（只在排错 / 改危险代码时读）：

| 想干什么 | 看哪里 |
| --- | --- |
| 分层 / 目录 / 类型结构 / 新增工具步骤 | [dev/architecture.md](dev/architecture.md) |
| 踩过的坑、别做什么 | [dev/pitfalls.md](dev/pitfalls.md) |
| 工具页区块可拖拽 / 布局记忆 / 恢复默认布局（新页面照这个做） | [dev/layout.md](dev/layout.md) |
| 验证纪律：这轮该跑哪些自检组 / 全量例外 / 验证预算 | [dev/verification.md](dev/verification.md) |
| Live2D 桌宠：Cubism Core / 自写软件渲染器 / 桌宠窗口 / 模型格式与坑 | [dev/live2d.md](dev/live2d.md) |
