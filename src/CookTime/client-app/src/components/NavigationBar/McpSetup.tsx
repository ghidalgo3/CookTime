import { useState } from "react";
import { useAuthentication } from "../Authentication/AuthenticationContext";
import { Button, ButtonGroup, Modal, Nav, ToggleButton } from "react-bootstrap";
import { McpIcon } from "../SVG";

const agents = [
  {
    name: "ChatGPT",
    id: "chatgpt",
    start: <>Open <strong>Plugins</strong> on the web. Select <strong>+ → Add custom MCP server</strong>.</>,
    finish: <>Review the permissions, choose <strong>Create as a plugin</strong> and install CookTime. In a new chat, select <strong>@CookTime</strong>.</>
  },
  {
    name: "Claude",
    id: "claude",
    start: <>Open <strong>Connectors</strong> in Claude and select <strong>Add custom connector</strong>.</>,
    finish: <>Save the connector, select <strong>Connect</strong> and enable CookTime in your chat.</>
  },
  {
    name: "Muse",
    id: "muse",
    start: <>If your Muse workspace supports custom MCP connections, open its integration settings and add a remote server.</>,
    finish: <>If prompted for scopes, enter <code>openid offline_access cooktime.read cooktime.write</code>. Save the connection and select CookTime.</>
  }
];

function CopyField({ label, value }: { label: string; value: string }) {
  const [status, setStatus] = useState("");

  async function copy() {
    try {
      await navigator.clipboard.writeText(value);
      setStatus("Copied");
    } catch {
      setStatus("Select the text to copy it manually.");
    }
  }

  return (
    <div className="d-flex align-items-center justify-content-between gap-2 border rounded px-3 py-2 mb-2">
      <div>
        <div className="small text-body-secondary">{label}</div>
        <code>{value}</code>
        <span role="status" className="d-block small">{status}</span>
      </div>
      <Button className="text-nowrap" variant="outline-primary" size="sm" onClick={copy} aria-label={`Copy ${label}`}>
        <i className="bi bi-copy" aria-hidden="true" /> Copy
      </Button>
    </div>
  );
}

export default function McpSetup() {
  const { user } = useAuthentication();
  const [show, setShow] = useState(false);
  const [agent, setAgent] = useState(agents[0]);
  const title = "Connect CookTime to your AI agent";

  return (
    <>
      <Nav.Link as="button" type="button" title={`${title} (MCP)`} aria-label={`${title} (MCP)`}
        aria-haspopup="dialog" onClick={() => setShow(true)}>
        {McpIcon}
      </Nav.Link>
      <Modal show={show} onHide={() => setShow(false)} centered scrollable aria-labelledby="mcp-title">
        <Modal.Header closeButton>
          <Modal.Title id="mcp-title" as="h2" className="fs-5">{title}</Modal.Title>
        </Modal.Header>
        <Modal.Body className="mcp-setup">
          <ButtonGroup className="w-100 mb-3" aria-label="Choose your agent">
            {agents.map(a => (
              <ToggleButton key={a.id} id={`mcp-${a.id}`} type="radio" name="mcp-agent"
                variant="outline-primary" value={a.id} checked={agent === a} onChange={() => setAgent(a)}>
                {a.name}
              </ToggleButton>
            ))}
          </ButtonGroup>
          <ol className="ps-4 mb-3">
            <li className="mb-2">{agent.start}</li>
            <li className="mb-2">
              <p className="mb-2">Name it <strong>CookTime</strong>. Choose <strong>OAuth</strong>, enter the details below and leave the client secret blank.</p>
              <CopyField label="Server URL" value="https://letscooktime.com/mcp" />
              <CopyField key={agent.id} label="Client ID" value={agent.id} />
            </li>
            <li>{agent.finish}</li>
          </ol>
          <p>When prompted, sign in to CookTime with Google. Review the permissions before approving. Write access lets your agent create, edit and delete recipes you manage.</p>
          {user?.roles.includes("Administrator") && (
            <p>To curate shared ingredient relationships and USDA nutrition links, request <code>cooktime.ingredients</code> alongside
              <code> cooktime.read</code> for inspection or <code>cooktime.write</code> for editing. Reconnect to approve the additional access.</p>
          )}
          <div className="bg-body-tertiary rounded p-3">
            <strong>Try asking {agent.name}</strong>
            <div>“Find pancake recipes on CookTime and show me the ingredients for one.”</div>
          </div>
        </Modal.Body>
      </Modal>
    </>
  );
}
