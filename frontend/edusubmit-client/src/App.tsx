
import { useEffect, useRef, useState } from "react";
import {
  HubConnectionBuilder,
  LogLevel,
  type HubConnection,
} from "@microsoft/signalr";

import "./App.css";

type SubmissionNotification = {
  studentId: number;
  submissionId: number;
  status: string;
  message: string;
  sentAt: string;
};

type ConnectionStatus =
  | "Chưa kết nối"
  | "Đang kết nối..."
  | "Đã kết nối"
  | "Đang kết nối lại..."
  | "Đã ngắt kết nối"
  | "Lỗi kết nối";

const HUB_URL = "http://localhost:5002/hubs/submissions";

function App() {
  const connectionRef = useRef<HubConnection | null>(null);

  const [studentId, setStudentId] = useState("1");
  const [status, setStatus] =
    useState<ConnectionStatus>("Chưa kết nối");

  const [notifications, setNotifications] =
    useState<SubmissionNotification[]>([]);

  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");
  const [isSending, setIsSending] = useState(false);

  const isConnected = status === "Đã kết nối";

  // Kết nối SignalR
  const connectSignalR = async () => {
    const numericStudentId = Number(studentId);

    if (!Number.isInteger(numericStudentId) || numericStudentId <= 0) {
      setError("ID sinh viên phải là số nguyên dương.");
      return;
    }

    if (connectionRef.current) {
      return;
    }

    setError("");
    setNotice("");
    setStatus("Đang kết nối...");

    const connection = new HubConnectionBuilder()
      .withUrl(HUB_URL)
      .withAutomaticReconnect()
      .configureLogging(LogLevel.Information)
      .build();

    // Nhận thông báo từ Server
    connection.on(
      "ReceiveNotification",
      (notification: SubmissionNotification) => {
        setNotifications((previous) => [
          notification,
          ...previous,
        ]);
      }
    );

    // Khi SignalR bắt đầu kết nối lại
    connection.onreconnecting(() => {
      setStatus("Đang kết nối lại...");
      setNotice("Mất kết nối. Đang thử kết nối lại...");
    });

    // Khi kết nối được phục hồi
    connection.onreconnected(async () => {
      try {
        await connection.invoke(
          "JoinStudentGroup",
          numericStudentId
        );

        setStatus("Đã kết nối");
        setNotice("Kết nối đã được phục hồi.");
      } catch (err) {
        setStatus("Đã ngắt kết nối");
        setError(
          err instanceof Error ? err.message : String(err)
        );
      }
    });

    connection.onclose(() => {
      setStatus("Đã ngắt kết nối");
    });

    connectionRef.current = connection;

    try {
      await connection.start();

      // Đăng ký nhận thông báo của sinh viên
      await connection.invoke(
        "JoinStudentGroup",
        numericStudentId
      );

      setStatus("Đã kết nối");
      setNotice(`Đã kết nối cho sinh viên ${numericStudentId}.`);
    } catch (err) {
      connectionRef.current = null;

      await connection.stop();

      setStatus("Lỗi kết nối");
      setError(
        err instanceof Error ? err.message : String(err)
      );
    }
  };

  // Ngắt kết nối SignalR
  const disconnectSignalR = async () => {
    if (connectionRef.current) {
      await connectionRef.current.stop();
      connectionRef.current = null;
    }

    setStatus("Đã ngắt kết nối");
    setNotice("Đã ngắt kết nối SignalR.");
  };

  // Gửi thông báo thử nghiệm qua Notification Service
  const sendTestNotification = async () => {
    if (!isConnected) {
      setError("Bạn cần kết nối SignalR trước.");
      return;
    }

    const numericStudentId = Number(studentId);

    setIsSending(true);
    setError("");
    setNotice("");

    try {
      const response = await fetch(
        `http://localhost:5002/api/dev/notifications/students/${numericStudentId}`,
        {
          method: "POST",
          headers: {
            "Content-Type": "application/json",
          },
          body: JSON.stringify({
            submissionId: 15,
            status: "Graded",
            message: "Bài nộp số 15 của bạn đã được chấm xong!",
          }),
        }
      );

      const result = await response.json();

      if (!response.ok) {
        throw new Error(
          result.detail
            ? JSON.stringify(result.detail)
            : result.message ?? "Không gửi được thông báo."
        );
      }

      setNotice("Notification Service đã gửi thông báo thành công.");
    } catch (err) {
      setError(
        err instanceof Error ? err.message : String(err)
      );
    } finally {
      setIsSending(false);
    }
  };

  // Ngắt kết nối khi rời khỏi giao diện
  useEffect(() => {
    return () => {
      if (connectionRef.current) {
        void connectionRef.current.stop();
        connectionRef.current = null;
      }
    };
  }, []);

  return (
    <main className="app-container">
      <header className="header">
        <div>
          <div className="brand">EDUSUBMIT</div>
          <h1>Trung tâm thông báo</h1>
          <p>
            Theo dõi trạng thái bài nộp và nhận kết quả theo thời gian thực.
          </p>
        </div>

        <div className={`status-badge ${isConnected ? "online" : "offline"}`}>
          <span className="status-dot"></span>
          {status}
        </div>
      </header>

      <section className="connection-card">
        <div className="section-heading">
          <div>
            <h2>Kết nối SignalR</h2>
            <p>Đăng ký nhận thông báo dành riêng cho sinh viên.</p>
          </div>
          <span className="protocol-label">WEBSOCKET / SIGNALR</span>
        </div>

        <form
          className="connection-form"
          onSubmit={(event) => {
            event.preventDefault();
            void connectSignalR();
          }}
        >
          <div className="input-group">
            <label htmlFor="studentId">ID sinh viên</label>
            <input
              id="studentId"
              type="number"
              min="1"
              value={studentId}
              onChange={(event) => setStudentId(event.target.value)}
              disabled={isConnected}
              placeholder="Nhập ID sinh viên"
            />
          </div>

          {!isConnected ? (
            <button className="primary-button" type="submit">
              Kết nối
            </button>
          ) : (
            <button
              className="danger-button"
              type="button"
              onClick={() => void disconnectSignalR()}
            >
              Ngắt kết nối
            </button>
          )}
        </form>

        <div className="server-address">
          <span>SignalR Server</span>
          <code>{HUB_URL}</code>
        </div>

        {error && <div className="message error-message">{error}</div>}
        {notice && <div className="message success-message">{notice}</div>}
      </section>

      <section className="test-card">
        <div>
          <h2>Kiểm thử thông báo</h2>
          <p>
            Gửi một thông báo thử nghiệm đến sinh viên đang kết nối.
          </p>
        </div>

        <button
          className="primary-button"
          type="button"
          onClick={() => void sendTestNotification()}
          disabled={!isConnected || isSending}
        >
          {isSending ? "Đang gửi..." : "Gửi thông báo thử"}
        </button>
      </section>

      <section className="notification-section">
        <div className="section-heading">
          <div>
            <h2>Lịch sử thông báo</h2>
            <p>Các thông báo nhận được từ Notification Service.</p>
          </div>

          <span className="count-badge">
            {notifications.length} thông báo
          </span>
        </div>

        {notifications.length === 0 ? (
          <div className="empty-state">
            <div className="empty-icon">♧</div>
            <h3>Chưa có thông báo</h3>
            <p>
              Kết nối SignalR và gửi thông báo thử nghiệm để bắt đầu.
            </p>
          </div>
        ) : (
          <div className="notification-list">
            {notifications.map((notification, index) => (
              <article
                className="notification-item"
                key={`${notification.submissionId}-${notification.sentAt}-${index}`}
              >
                <div className="notification-icon">✓</div>

                <div className="notification-content">
                  <div className="notification-top">
                    <strong>
                      Bài nộp #{notification.submissionId}
                    </strong>
                    <span className="graded-badge">
                      {notification.status}
                    </span>
                  </div>

                  <p>{notification.message}</p>

                  <span className="notification-time">
                    {new Date(notification.sentAt).toLocaleString("vi-VN")}
                  </span>
                </div>
              </article>
            ))}
          </div>
        )}
      </section>

      <footer className="footer">
        EduSubmit · Hệ thống nộp bài và chấm bài tự động
      </footer>
    </main>
  );
}

export default App;
