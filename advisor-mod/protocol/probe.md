# 本机消息协议

[English](probe.en.md)

## 建议消息

[Schema](v1.schema.json) 描述 v1 消息。单个 UTF-8 JSON 对象原子写入文件，开发回放中每行一个。消息类型为 context、pending、advice、blocked 和 revoke。实现拒绝重复字段、非有限数字、超长数据及错误类型。

## 新旧状态

会话、当前局面和选择代次用于阻止过时建议。初步结果不会显示为建议或触发出招。面板继续显示计算中，收到本回合的最终建议后才显示招式和目标。出招前还会重新核对战斗状态和所选动作。[合成协议测试](../../tests/advisor/fixtures/protocol.jsonl)覆盖正常与拒绝路径。
