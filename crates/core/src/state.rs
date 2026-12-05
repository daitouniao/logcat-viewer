//! 句柄状态机与「状态 × 操作」矩阵（design D23）。
//! 表外组合一律 `INVALID_STATE`；`CLOSED` 列的各读取入口返回 `CLOSED`。

use crate::error::{
    CoreError, CoreResult, CLOSED, FAILED, HANDLE_INVALID, INVALID_STATE, STOPPED,
};

#[derive(Clone, Copy, PartialEq, Eq, Debug)]
pub enum State {
    PlanReady,
    Committing,
    Loaded,
    Running,
    Stopping,
    Stopped,
    Failed,
    Closed,
    /// 后台关键线程 panic 后的不可恢复句柄：只可轮询事件与关闭。
    Poisoned,
}

#[derive(Clone, Copy, PartialEq, Eq, Debug)]
pub enum Op {
    Commit,
    Feed,
    Stop,
    Promote,
    Close,
    PollEvents,
    GetProgress,
    GetDescriptor,
    Cancel,
    FreeHandle,
    RowCount,
    Page,
    OpenQuery,
    Mark,
    Unmark,
    ClearMarks,
    NextMark,
    PrevMark,
    MarkCount,
    MarkBits,
}

impl Op {
    pub fn name(self) -> &'static str {
        match self {
            Op::Commit => "commit",
            Op::Feed => "feed",
            Op::Stop => "stop",
            Op::Promote => "promote",
            Op::Close => "close",
            Op::PollEvents => "poll_events",
            Op::GetProgress => "get_progress",
            Op::GetDescriptor => "get_descriptor",
            Op::Cancel => "cancel",
            Op::FreeHandle => "free_handle",
            Op::RowCount => "row_count",
            Op::Page => "page",
            Op::OpenQuery => "open_query",
            Op::Mark => "mark",
            Op::Unmark => "unmark",
            Op::ClearMarks => "clear_marks",
            Op::NextMark => "next_mark",
            Op::PrevMark => "prev_mark",
            Op::MarkCount => "mark_count",
            Op::MarkBits => "mark_bits",
        }
    }
}

/// 按 D23 矩阵判定；`Ok(())` 表示允许继续执行。
pub fn check(state: State, op: Op) -> CoreResult<()> {
    use Op::*;
    use State::*;
    let code = match (op, state) {
        // close 在任何状态合法（幂等）；free_handle 仅 Closed 合法
        (Close, _) => return Ok(()),
        (FreeHandle, Closed) => return Ok(()),
        (FreeHandle, _) => INVALID_STATE,
        // 其余操作在 Closed 上的返回码
        (_, Closed) => CLOSED,
        // 作废句柄只放行事件轮询；其余（含描述/进度/停止/取消/推入）一律作废码
        (PollEvents, _) => return Ok(()),
        (_, Poisoned) => HANDLE_INVALID,
        (RowCount, Loaded | Running | Stopping | Stopped)
        | (Page, Loaded | Running | Stopping | Stopped)
        // 查询按源类型在开启入口细分：Loaded 走文件源路径，采集三态走实时路径。
        | (OpenQuery, Loaded | Running | Stopping | Stopped) => return Ok(()),
        (RowCount, _) | (Page, _) | (OpenQuery, _) => INVALID_STATE,
        (Mark, Loaded | Running | Stopping | Stopped)
        | (Unmark, Loaded | Running | Stopping | Stopped)
        | (ClearMarks, Loaded | Running | Stopping | Stopped)
        | (NextMark, Loaded | Running | Stopping | Stopped)
        | (PrevMark, Loaded | Running | Stopping | Stopped)
        | (MarkCount, Loaded | Running | Stopping | Stopped)
        | (MarkBits, Loaded | Running | Stopping | Stopped) => return Ok(()),
        (Mark, _)
        | (Unmark, _)
        | (ClearMarks, _)
        | (NextMark, _)
        | (PrevMark, _)
        | (MarkCount, _)
        | (MarkBits, _) => INVALID_STATE,
        (Commit, PlanReady) => return Ok(()),
        (Commit, _) => INVALID_STATE,
        (Feed, Running) => return Ok(()),
        (Feed, Stopping) | (Feed, Stopped) => STOPPED,
        (Feed, Failed) => FAILED,
        (Feed, _) => INVALID_STATE,
        (Stop, Running) | (Stop, Stopping) | (Stop, Stopped) => return Ok(()),
        (Stop, Failed) => FAILED,
        (Stop, _) => INVALID_STATE,
        (Promote, Stopped) => return Ok(()),
        (Promote, Failed) => FAILED,
        (Promote, _) => INVALID_STATE,
        (GetProgress, _) => return Ok(()),
        (GetDescriptor, PlanReady) => INVALID_STATE,
        (GetDescriptor, _) => return Ok(()),
        (Cancel, PlanReady) | (Cancel, Committing) => return Ok(()),
        (Cancel, _) => INVALID_STATE,
    };
    Err(CoreError::new(code))
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::error::code_name;

    const STATES: [State; 9] = [
        State::PlanReady,
        State::Committing,
        State::Loaded,
        State::Running,
        State::Stopping,
        State::Stopped,
        State::Failed,
        State::Closed,
        State::Poisoned,
    ];

    fn allowed(state: State, op: Op) -> Option<i32> {
        check(state, op).err().map(|e| e.code)
    }

    #[test]
    fn state_commit_twice_invalid() {
        assert_eq!(allowed(State::PlanReady, Op::Commit), None);
        assert_eq!(allowed(State::Committing, Op::Commit), Some(INVALID_STATE));
        assert_eq!(allowed(State::Loaded, Op::Commit), Some(INVALID_STATE));
        assert_eq!(allowed(State::Closed, Op::Commit), Some(CLOSED));
    }

    #[test]
    fn state_capture_states_allow_row_count_and_page() {
        for state in [State::Running, State::Stopping, State::Stopped] {
            assert_eq!(allowed(state, Op::RowCount), None, "{state:?} 上读行数放行");
            assert_eq!(allowed(state, Op::Page), None, "{state:?} 上取页放行");
        }
    }

    #[test]
    fn state_capture_states_allow_mark_ops() {
        let ops = [
            Op::Mark,
            Op::Unmark,
            Op::ClearMarks,
            Op::NextMark,
            Op::PrevMark,
            Op::MarkCount,
            Op::MarkBits,
        ];
        for state in [State::Running, State::Stopping, State::Stopped] {
            for op in ops {
                assert_eq!(
                    allowed(state, op),
                    None,
                    "{state:?} 上 {} 放行",
                    op.name()
                );
            }
        }
    }

    #[test]
    fn state_promote_only_stopped() {
        for state in STATES {
            let expected = match state {
                State::Stopped => None,
                State::Failed => Some(FAILED),
                State::Closed => Some(CLOSED),
                State::Poisoned => Some(HANDLE_INVALID),
                _ => Some(INVALID_STATE),
            };
            assert_eq!(
                allowed(state, Op::Promote),
                expected,
                "{state:?} 上 promote 判定不符"
            );
        }
    }

    #[test]
    fn state_open_query_capture_states() {
        for state in [State::Running, State::Stopping, State::Stopped] {
            assert_eq!(
                allowed(state, Op::OpenQuery),
                None,
                "{state:?} 上采集查询放行"
            );
        }
    }

    #[test]
    fn state_open_query_file_source_unchanged() {
        for state in [
            State::PlanReady,
            State::Committing,
            State::Loaded,
            State::Failed,
            State::Closed,
            State::Poisoned,
        ] {
            let expected = match state {
                State::Loaded => None,
                State::Closed => Some(CLOSED),
                State::Poisoned => Some(HANDLE_INVALID),
                _ => Some(INVALID_STATE),
            };
            assert_eq!(
                allowed(state, Op::OpenQuery),
                expected,
                "文件源口径：{state:?} 上查询判定不符"
            );
        }
    }

    #[test]
    fn state_free_before_close_invalid() {
        for state in STATES {
            if state == State::Closed {
                assert_eq!(allowed(state, Op::FreeHandle), None);
            } else {
                assert_eq!(
                    allowed(state, Op::FreeHandle),
                    Some(INVALID_STATE),
                    "{} 上 free 应被拒",
                    "state"
                );
            }
        }
    }

    #[test]
    fn state_matrix_marks() {
        let ops = [
            Op::Mark,
            Op::Unmark,
            Op::ClearMarks,
            Op::NextMark,
            Op::PrevMark,
            Op::MarkCount,
            Op::MarkBits,
        ];
        for op in ops {
            for state in STATES {
                let expected = match state {
                    State::Loaded | State::Running | State::Stopping | State::Stopped => None,
                    State::Closed => Some(CLOSED),
                    State::Poisoned => Some(HANDLE_INVALID),
                    _ => Some(INVALID_STATE),
                };
                assert_eq!(
                    allowed(state, op),
                    expected,
                    "{} × {:?}",
                    op.name(),
                    state
                );
            }
        }
    }

    #[test]
    fn state_matrix_matches_d23() {
        // 逐格表（D23 矩阵的完整副本，防止实现随手放宽）
        let table: [(Op, [Option<i32>; 9]); 20] = [
            (
                Op::Commit,
                [None, Some(5), Some(5), Some(5), Some(5), Some(5), Some(5), Some(4), Some(20)],
            ),
            (
                Op::Feed,
                [Some(5), Some(5), Some(5), None, Some(2), Some(2), Some(3), Some(4), Some(20)],
            ),
            (
                Op::Stop,
                [Some(5), Some(5), Some(5), None, None, None, Some(3), Some(4), Some(20)],
            ),
            (
                Op::Promote,
                [Some(5), Some(5), Some(5), Some(5), Some(5), None, Some(3), Some(4), Some(20)],
            ),
            (
                Op::Close,
                [None, None, None, None, None, None, None, None, None],
            ),
            (
                Op::PollEvents,
                [None, None, None, None, None, None, None, Some(4), None],
            ),
            (
                Op::GetProgress,
                [None, None, None, None, None, None, None, Some(4), Some(20)],
            ),
            (
                Op::GetDescriptor,
                [Some(5), None, None, None, None, None, None, Some(4), Some(20)],
            ),
            (
                Op::Cancel,
                [None, None, Some(5), Some(5), Some(5), Some(5), Some(5), Some(4), Some(20)],
            ),
            (
                Op::FreeHandle,
                [Some(5), Some(5), Some(5), Some(5), Some(5), Some(5), Some(5), None, Some(5)],
            ),
            (
                Op::RowCount,
                [Some(5), Some(5), None, None, None, None, Some(5), Some(4), Some(20)],
            ),
            (
                Op::Page,
                [Some(5), Some(5), None, None, None, None, Some(5), Some(4), Some(20)],
            ),
            (
                Op::OpenQuery,
                [Some(5), Some(5), None, None, None, None, Some(5), Some(4), Some(20)],
            ),
            (
                Op::Mark,
                [Some(5), Some(5), None, None, None, None, Some(5), Some(4), Some(20)],
            ),
            (
                Op::Unmark,
                [Some(5), Some(5), None, None, None, None, Some(5), Some(4), Some(20)],
            ),
            (
                Op::ClearMarks,
                [Some(5), Some(5), None, None, None, None, Some(5), Some(4), Some(20)],
            ),
            (
                Op::NextMark,
                [Some(5), Some(5), None, None, None, None, Some(5), Some(4), Some(20)],
            ),
            (
                Op::PrevMark,
                [Some(5), Some(5), None, None, None, None, Some(5), Some(4), Some(20)],
            ),
            (
                Op::MarkCount,
                [Some(5), Some(5), None, None, None, None, Some(5), Some(4), Some(20)],
            ),
            (
                Op::MarkBits,
                [Some(5), Some(5), None, None, None, None, Some(5), Some(4), Some(20)],
            ),
        ];
        for (op, row) in table {
            for (i, state) in STATES.iter().enumerate() {
                assert_eq!(
                    allowed(*state, op),
                    row[i],
                    "{} × {} 不合 D23（期望 {:?}）",
                    op.name(),
                    code_name(row[i].unwrap_or(0)),
                    row[i]
                );
            }
        }
    }
}