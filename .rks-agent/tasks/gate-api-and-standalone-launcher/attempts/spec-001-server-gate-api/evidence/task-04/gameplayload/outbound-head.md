# 单条请求对单个连接的出站字节（精确，空闲 Host、仅涉及的连接）

口径：一个连接从这次请求发出到它的栅栏应答到达之间收到的全部帧字节（含 15 字节帧头，不含栅栏应答本身）。请求者用请求后紧跟的步骤栅栏收口；同伴在请求者的栅栏应答之后再发一个栅栏收口。序列取自 TASK-01 的表征步骤。

| 步骤 | 请求 | 连接 | 角色 | 字节 | 帧数 |
|---|---:|---:|---:|---:|---:|
| solo login | LOGIN | solo | 请求者 | 339 | 7 |
| solo create | CREATE_CHARACTER | solo | 请求者 | 134 | 2 |
| solo first select | SELECT_CHARACTER | solo | 请求者 | 39603 | 201 |
| solo return to selection | RETURN_SELECT_CHARACTER | solo | 请求者 | 157 | 3 |
| solo reselect | SELECT_CHARACTER | solo | 请求者 | 39585 | 200 |
| solo return to selection 2 | RETURN_SELECT_CHARACTER | solo | 请求者 | 157 | 3 |
| solo create second | CREATE_CHARACTER | solo | 请求者 | 222 | 2 |
| solo select second | SELECT_CHARACTER | solo | 请求者 | 39694 | 201 |
| leader set user area 1:1 | SET_USER_AREA | leader | 请求者 | 52 | 2 |
| leader set user area 1:1 | SET_USER_AREA | member | 同伴 | 40 | 1 |
| member set user area 1:1 | SET_USER_AREA | member | 请求者 | 308 | 5 |
| member set user area 1:1 | SET_USER_AREA | leader | 同伴 | 283 | 4 |
| leader position | SET_USER_POSITION | leader | 请求者 | 24 | 1 |
| leader position | SET_USER_POSITION | member | 同伴 | 24 | 1 |
| leader invites | REQUEST_PEER | leader | 请求者 | 0 | 0 |
| leader invites | REQUEST_PEER | member | 同伴 | 28 | 1 |
| member accepts | RESPONSE_PEER | member | 请求者 | 212 | 5 |
| member accepts | RESPONSE_PEER | leader | 同伴 | 214 | 5 |
| leader opens dungeon selection | ENTER_SELECT_DUNGEON | leader | 请求者 | 628 | 6 |
| leader opens dungeon selection | ENTER_SELECT_DUNGEON | member | 同伴 | 628 | 6 |
| leader selects dungeon 144 | SELECT_DUNGEON | leader | 请求者 | 1367 | 10 |
| leader selects dungeon 144 | SELECT_DUNGEON | member | 同伴 | 1367 | 10 |
| leader finishes loading | FINISH_LOADING | leader | 请求者 | 36 | 2 |
| leader finishes loading | FINISH_LOADING | member | 同伴 | 0 | 0 |
| member finishes loading | FINISH_LOADING | member | 请求者 | 36 | 2 |
| member finishes loading | FINISH_LOADING | leader | 同伴 | 0 | 0 |
| leader leaves the dungeon | EPLP | leader | 请求者 | 521 | 10 |
| leader leaves the dungeon | EPLP | member | 同伴 | 521 | 10 |
| leader position after run | SET_USER_POSITION | leader | 请求者 | 24 | 1 |
| leader position after run | SET_USER_POSITION | member | 同伴 | 24 | 1 |
| leader opens dungeon selection 2 | ENTER_SELECT_DUNGEON | leader | 请求者 | 628 | 6 |
| leader opens dungeon selection 2 | ENTER_SELECT_DUNGEON | member | 同伴 | 628 | 6 |
| leader selects dungeon 144 again | SELECT_DUNGEON | leader | 请求者 | 1367 | 10 |
| leader selects dungeon 144 again | SELECT_DUNGEON | member | 同伴 | 1367 | 10 |
