'use strict';

// 在同一进程内运行全部测试。
// 说明：某些受限环境会禁止 `node --test` 启动子进程（spawn EPERM），
// 直接 require 测试文件则不依赖子进程，效果相同。
require('./store.test.js');
require('./engine.test.js');
require('./binance.test.js');
require('./server.test.js');
